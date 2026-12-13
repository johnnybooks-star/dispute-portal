# PostgreSQL for the disputes and notifications schemas: RDS, in the data subnets, reachable only from the cluster, TLS
# required, encrypted with the data key, with point-in-time recovery. The administrator's password is created and
# rotated by RDS in Secrets Manager, so Terraform never sees it. The schema owner, its database and the service
# logins are created once by the bootstrap, with the passwords from the secrets module (infra/terraform/README.md), in
# the order scripts/migrate-without-superuser.sh proves in CI.

data "aws_partition" "current" {}

resource "aws_db_subnet_group" "this" {
  name       = var.name
  subnet_ids = var.subnet_ids
}

resource "aws_security_group" "this" {
  name        = "${var.name}-postgres"
  description = "PostgreSQL: from the Kubernetes cluster only"
  vpc_id      = var.vpc_id
}

resource "aws_vpc_security_group_ingress_rule" "from_cluster" {
  security_group_id            = aws_security_group.this.id
  description                  = "PostgreSQL from the cluster's nodes and pods"
  referenced_security_group_id = var.client_security_group_id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

resource "aws_db_parameter_group" "this" {
  name   = var.name
  family = "postgres${split(".", var.engine_version)[0]}"

  # Refuse any connection without TLS; the services connect with VerifyFull and the region's CA bundle.
  parameter {
    name  = "rds.force_ssl"
    value = "1"
  }

  # A failing statement is not copied into the log: a CREATE ROLE or ALTER ROLE that fails would put its password
  # there, and the log is kept a year. The error itself is still logged.
  parameter {
    name  = "log_min_error_statement"
    value = "panic"
  }

  # Nor are bind parameters, which hold clients' details, logged with a slow or failing statement.
  parameter {
    name  = "log_parameter_max_length"
    value = "0"
  }

  parameter {
    name  = "log_parameter_max_length_on_error"
    value = "0"
  }

  # Statements slower than a second, and lock waits, in the PostgreSQL log.
  parameter {
    name  = "log_min_duration_statement"
    value = "1000"
  }

  parameter {
    name  = "log_lock_waits"
    value = "1"
  }

  # A session left idle inside a transaction holds locks; end it after a minute.
  parameter {
    name  = "idle_in_transaction_session_timeout"
    value = "60000"
  }
}

data "aws_caller_identity" "current" {}

data "aws_iam_policy_document" "monitoring_assume" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["monitoring.rds.amazonaws.com"]
    }
    condition {
      test     = "StringEquals"
      variable = "aws:SourceAccount"
      values   = [data.aws_caller_identity.current.account_id]
    }
  }
}

resource "aws_iam_role" "monitoring" {
  name               = "${var.name}-rds-monitoring"
  assume_role_policy = data.aws_iam_policy_document.monitoring_assume.json
}

resource "aws_iam_role_policy_attachment" "monitoring" {
  role       = aws_iam_role.monitoring.name
  policy_arn = "arn:${data.aws_partition.current.partition}:iam::aws:policy/service-role/AmazonRDSEnhancedMonitoringRole"
}

# The PostgreSQL log, kept as long as the other logs, before RDS creates the group itself.
resource "aws_cloudwatch_log_group" "postgresql" {
  name              = "/aws/rds/instance/${var.name}/postgresql"
  retention_in_days = var.log_retention_days
  kms_key_id        = var.logs_key_arn
  tags              = { cost-category = "governance" }
}

resource "aws_cloudwatch_log_group" "upgrade" {
  name              = "/aws/rds/instance/${var.name}/upgrade"
  retention_in_days = var.log_retention_days
  kms_key_id        = var.logs_key_arn
  tags              = { cost-category = "governance" }
}

resource "aws_db_instance" "this" {
  # checkov:skip=CKV_AWS_161:The services log in with passwords from Secrets Manager; they do not create IAM tokens (ADR-0021)
  identifier     = var.name
  engine         = "postgres"
  engine_version = var.engine_version
  instance_class = var.instance_class

  # No application database here: the schema owner creates it in the bootstrap, so it owns it (README). The
  # administrator only creates that owner.
  username                      = "platform_admin"
  manage_master_user_password   = true
  master_user_secret_kms_key_id = var.data_key_arn

  # Passwords for the application's logins; the services do not use IAM tokens (ADR-0021).
  iam_database_authentication_enabled = false

  allocated_storage     = var.storage_gib
  max_allocated_storage = var.max_storage_gib
  storage_type          = "gp3"
  storage_encrypted     = true
  kms_key_id            = var.data_key_arn

  db_subnet_group_name   = aws_db_subnet_group.this.name
  vpc_security_group_ids = [aws_security_group.this.id]
  publicly_accessible    = false
  parameter_group_name   = aws_db_parameter_group.this.name
  ca_cert_identifier     = "rds-ca-rsa2048-g1"

  # A synchronous standby in another zone, promoted automatically if the primary's zone fails.
  multi_az = var.multi_az

  backup_retention_period   = var.backup_retention_days
  backup_window             = "00:00-01:00"
  maintenance_window        = "sun:01:30-sun:02:30"
  copy_tags_to_snapshot     = true
  delete_automated_backups  = false
  deletion_protection       = var.deletion_protection
  skip_final_snapshot       = false
  final_snapshot_identifier = "${var.name}-final"

  auto_minor_version_upgrade = true
  apply_immediately          = false

  performance_insights_enabled          = true
  performance_insights_kms_key_id       = var.data_key_arn
  performance_insights_retention_period = 7
  monitoring_interval                   = 60
  monitoring_role_arn                   = aws_iam_role.monitoring.arn
  enabled_cloudwatch_logs_exports       = ["postgresql", "upgrade"]

  depends_on = [aws_cloudwatch_log_group.postgresql, aws_cloudwatch_log_group.upgrade]
}
