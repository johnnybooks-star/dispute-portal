# Kafka for the dispute events: MSK, Kafka 4.1 in KRaft mode, one broker per zone in the data subnets, reachable only
# from the cluster. Clients authenticate with SASL/SCRAM over TLS, one user per service (ADR-0021); there is no
# unauthenticated or plain-text listener. Topics are never created on demand, and once the bootstrap has written the
# ACLs, a user may do only what its ACLs allow.

resource "aws_security_group" "this" {
  name        = "${var.name}-kafka"
  description = "Kafka: SASL/SCRAM over TLS from the Kubernetes cluster only"
  vpc_id      = var.vpc_id
}

resource "aws_vpc_security_group_ingress_rule" "from_cluster" {
  security_group_id            = aws_security_group.this.id
  description                  = "SASL/SCRAM over TLS from the cluster's nodes and pods"
  referenced_security_group_id = var.client_security_group_id
  ip_protocol                  = "tcp"
  from_port                    = 9096
  to_port                      = 9096
}

resource "aws_msk_configuration" "this" {
  name           = var.name
  kafka_versions = [var.kafka_version]

  # Durability: three copies, a write needs two (the producers wait for all in-sync replicas), and an out-of-date
  # replica never becomes leader. The event topic has three partitions, keyed by dispute.
  server_properties = <<-PROPERTIES
    auto.create.topics.enable=false
    default.replication.factor=3
    min.insync.replicas=2
    num.partitions=3
    unclean.leader.election.enable=false
    allow.everyone.if.no.acl.found=${var.require_acls ? "false" : "true"}
  PROPERTIES
}

resource "aws_cloudwatch_log_group" "brokers" {
  name              = "/aws/msk/${var.name}/brokers"
  retention_in_days = var.log_retention_days
  kms_key_id        = var.logs_key_arn
  tags              = { cost-category = "governance" }
}

resource "aws_msk_cluster" "this" {
  cluster_name           = var.name
  kafka_version          = var.kafka_version
  number_of_broker_nodes = length(var.subnet_ids)

  broker_node_group_info {
    instance_type   = var.instance_type
    client_subnets  = var.subnet_ids
    security_groups = [aws_security_group.this.id]

    storage_info {
      ebs_storage_info {
        volume_size = var.volume_gib
      }
    }
  }

  client_authentication {
    unauthenticated = false
    sasl {
      scram = true
    }
  }

  encryption_info {
    encryption_at_rest_kms_key_arn = var.data_key_arn
    encryption_in_transit {
      client_broker = "TLS"
      in_cluster    = true
    }
  }

  configuration_info {
    arn      = aws_msk_configuration.this.arn
    revision = aws_msk_configuration.this.latest_revision
  }

  logging_info {
    broker_logs {
      cloudwatch_logs {
        enabled   = true
        log_group = aws_cloudwatch_log_group.brokers.name
      }
    }
  }

  # Broker and per-topic metrics, so consumer lag and under-replicated partitions can be alerted on.
  enhanced_monitoring = "PER_TOPIC_PER_BROKER"
}

# The SCRAM users. MSK reads each user's name and password from a secret named AmazonMSK_..., encrypted with a
# customer-managed key (the secrets module creates them).
resource "aws_msk_scram_secret_association" "this" {
  cluster_arn     = aws_msk_cluster.this.arn
  secret_arn_list = var.scram_secret_arns
}
