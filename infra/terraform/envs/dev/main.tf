# Development: the same design as production on smaller and cheaper settings. One NAT gateway, no database standby,
# shorter backups, and the database may be deleted. Logs are kept a year as in production: they are small, and the
# same audit rules apply. Still three zones, so Kafka keeps three replicas.

locals {
  region = "af-south-1"
}

provider "aws" {
  region              = local.region
  allowed_account_ids = [var.account_id]

  default_tags {
    tags = {
      service       = "dispute-portal"
      env           = "dev"
      owner         = "disputes-team"
      cost-category = "product"
      managed-by    = "terraform"
    }
  }
}

module "platform" {
  source = "../../modules/platform"

  zone_ids = ["afs1-az1", "afs1-az2", "afs1-az3"]

  name   = "dispute-portal-dev"
  region = local.region

  high_availability     = false
  deletion_protection   = false
  backup_retention_days = 7
  log_retention_days    = 365

  kubernetes_version       = "1.36"
  kubernetes_api_cidrs     = var.kubernetes_api_cidrs
  kubernetes_private_cidrs = var.kubernetes_private_cidrs
  admin_role_arns          = var.admin_role_arns
  node_instance_types      = ["m7i.large"]
  node_min                 = 2
  node_max                 = 4

  database_instance_class = "db.m6g.large"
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
