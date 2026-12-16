output "cluster_name" {
  description = "The EKS cluster, for aws eks update-kubeconfig."
  value       = module.eks.cluster_name
}

output "database_admin_secret_arn" {
  description = "Where RDS keeps the administrator's password, for the bootstrap only."
  value       = module.postgres.admin_secret_arn
}

output "application_secret_arn" {
  description = "The services' credentials in Secrets Manager."
  value       = module.secrets.application_secret_arn
}

output "owner_secret_arn" {
  description = "The schema owner's password in Secrets Manager."
  value       = module.secrets.owner_secret_arn
}

output "web_acl_arn" {
  description = "The WAF web ACL for the gateway's load balancer."
  value       = module.edge.web_acl_arn
}

# The chart's environment-specific values, ready for `terraform output -raw helm_values > values.<env>.yaml`. Image
# digests come from the release pipeline, not from here.
output "helm_values" {
  description = "Values for deploy/helm/dispute-portal in this environment."
  value = yamlencode({
    image = { registry = module.registry.registry }
    secrets = {
      existingSecret = "dispute-portal"
      ownerSecret    = "dispute-portal-owner"
    }
    # The External Secrets Operator fills both Secrets from Secrets Manager, with the role the eks module gives it.
    externalSecrets = {
      enabled        = true
      provider       = { aws = { service = "SecretsManager", region = var.region } }
      applicationKey = module.secrets.application_secret_name
      ownerKey       = module.secrets.owner_secret_name
    }
    database = {
      host        = module.postgres.address
      sslMode     = "VerifyFull"
      caConfigMap = "rds-ca-bundle"
    }
    kafka = {
      bootstrapServers = module.kafka.bootstrap_brokers
      ports            = [9096]
      settings = {
        "security.protocol" = "SASL_SSL"
        "sasl.mechanism"    = "SCRAM-SHA-512"
      }
      sasl = {
        enabled = true
        users = {
          worker        = module.secrets.kafka_users["worker"]
          notifications = module.secrets.kafka_users["notifications"]
        }
      }
    }
    coreBanking = { address = var.core_banking_address }
    messaging   = { address = var.messaging_address }
    evidence = {
      bucket        = module.evidence.bucket_name
      region        = var.region
      clamAv        = var.malware_scanner_address
      retentionDays = var.evidence_retention_days
    }
    signIn = {
      authority      = var.sign_in.authority
      clientId       = var.sign_in.client_id
      dataProtection = { existingClaim = var.gateway_keys_claim }
    }
    networkPolicy = {
      gatewayFrom   = [{ ipBlock = { cidr = module.network.public_cidr } }]
      databasePeers = [{ ipBlock = { cidr = module.network.data_cidr } }]
      kafkaPeers    = [{ ipBlock = { cidr = module.network.data_cidr } }]
    }
  })
}

output "evidence_bucket" {
  description = "The supporting-documents bucket, locked in compliance mode."
  value       = module.evidence.bucket_name
}
