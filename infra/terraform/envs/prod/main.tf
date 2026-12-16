# Production: everything in three zones, a standby database, private Kubernetes API, a year of logs.

locals {
  region = "af-south-1"
}

provider "aws" {
  region              = local.region
  allowed_account_ids = [var.account_id]

  # Every resource says what it is for, so the bill can be read by service, environment and purpose. A resource that
  # is governance (logs, firewall) or enablement (images) says so itself and overrides cost-category.
  default_tags {
    tags = {
      service       = "dispute-portal"
      env           = "prod"
      owner         = "disputes-team"
      cost-category = "product"
      managed-by    = "terraform"
    }
  }
}

module "platform" {
  source = "../../modules/platform"

  zone_ids = ["afs1-az1", "afs1-az2", "afs1-az3"]

  name   = "dispute-portal-prod"
  region = local.region

  high_availability     = true
  deletion_protection   = true
  backup_retention_days = 14
  log_retention_days    = 365

  kubernetes_version       = "1.36"
  kubernetes_api_cidrs     = var.kubernetes_api_cidrs
  kubernetes_private_cidrs = var.kubernetes_private_cidrs
  admin_role_arns          = var.admin_role_arns
  node_instance_types      = ["m7i.large"]
  node_min                 = 3
  node_max                 = 6

  # Every type here is offered in Cape Town (checked 13 December 2026): EC2 M7i since February 2026, RDS M8g since
  # July 2026 and MSK M7g brokers since March 2026.
  database_instance_class = "db.m8g.large"
  kafka_instance_type     = "kafka.m7g.large"
  kafka_require_acls      = var.kafka_require_acls
  credential_rotation     = var.credential_rotation

  sign_in               = { authority = var.sign_in_authority, client_id = var.sign_in_client_id }
  sign_in_client_secret = var.sign_in_client_secret
  core_banking_address  = var.core_banking_address

  messaging_address = var.messaging_address

  malware_scanner_address = var.malware_scanner_address
  messaging_provider_key  = var.messaging_provider_key
}
