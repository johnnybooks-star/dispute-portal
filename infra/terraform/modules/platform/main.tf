# Everything the dispute portal needs in one AWS account and region, wired together. Each environment (envs/dev,
# envs/prod) calls this with its own sizes. Its output is the chart's values for that environment, so the addresses,
# users and network ranges in Helm always match what Terraform built.

module "keys" {
  source = "../keys"
  name   = var.name
}

module "network" {
  source = "../network"

  name                 = var.name
  region               = var.region
  zone_ids             = var.zone_ids
  cidr                 = var.vpc_cidr
  nat_gateway_per_zone = var.high_availability
  logs_key_arn         = module.keys.logs_key_arn
  log_retention_days   = var.log_retention_days
}

module "secrets" {
  source = "../secrets"

  name         = var.name
  data_key_arn = module.keys.data_key_arn
  rotation     = var.credential_rotation

  sign_in_client_secret  = var.sign_in_client_secret
  messaging_provider_key = var.messaging_provider_key
}

module "eks" {
  source = "../eks"

  name                 = var.name
  region               = var.region
  kubernetes_version   = var.kubernetes_version
  subnet_ids           = module.network.app_subnet_ids
  public_access_cidrs  = var.kubernetes_api_cidrs
  private_access_cidrs = var.kubernetes_private_cidrs
  data_key_arn         = module.keys.data_key_arn
  logs_key_arn         = module.keys.logs_key_arn
  log_retention_days   = var.log_retention_days
  node_instance_types  = var.node_instance_types
  node_min             = var.node_min
  node_max             = var.node_max
  admin_role_arns      = var.admin_role_arns
  readable_secret_arns = [
    module.secrets.application_secret_arn,
    module.secrets.owner_secret_arn,
  ]
  bootstrap_secret_arns = [
    module.postgres.admin_secret_arn,
    module.secrets.owner_secret_arn,
    module.secrets.application_secret_arn,
    module.secrets.kafka_admin_secret_arn,
  ]
}

module "postgres" {
  source = "../postgres"

  name                     = var.name
  vpc_id                   = module.network.vpc_id
  subnet_ids               = module.network.data_subnet_ids
  client_security_group_id = module.eks.cluster_security_group_id
  instance_class           = var.database_instance_class
  multi_az                 = var.high_availability
  deletion_protection      = var.deletion_protection
  backup_retention_days    = var.backup_retention_days
  data_key_arn             = module.keys.data_key_arn
  logs_key_arn             = module.keys.logs_key_arn
  log_retention_days       = var.log_retention_days
}

module "kafka" {
  source = "../kafka"

  name                     = var.name
  vpc_id                   = module.network.vpc_id
  subnet_ids               = module.network.data_subnet_ids
  client_security_group_id = module.eks.cluster_security_group_id
  instance_type            = var.kafka_instance_type
  require_acls             = var.kafka_require_acls
  scram_secret_arns        = module.secrets.kafka_scram_secret_arns
  data_key_arn             = module.keys.data_key_arn
  logs_key_arn             = module.keys.logs_key_arn
  log_retention_days       = var.log_retention_days

  # MSK reads a SCRAM secret's value when the secret is associated, so the values must be written first.
  depends_on = [module.secrets]
}

module "registry" {
  source = "../registry"

  name         = var.name
  data_key_arn = module.keys.data_key_arn
}

module "edge" {
  source = "../edge"

  name               = var.name
  logs_key_arn       = module.keys.logs_key_arn
  log_retention_days = var.log_retention_days
}

module "evidence" {
  source = "../evidence"

  name           = var.name
  data_key_arn   = module.keys.data_key_arn
  cluster_name   = module.eks.cluster_name
  retention_days = var.evidence_retention_days
}
