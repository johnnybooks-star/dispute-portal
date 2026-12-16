# The chart's values that the platform module hands to Helm, checked against mocked AWS and random providers: no
# account, no network, no cost. AWS's computed values (URLs, addresses) are given fixed, realistic shapes, so the test
# checks what Terraform builds from them.

mock_provider "aws" {
  override_data {
    target = module.network.data.aws_availability_zones.pinned
    values = { names = ["af-south-1a", "af-south-1b", "af-south-1c"] }
  }

  # The mock's values are random text by default; ARNs and policies must have their real shapes even when mocked.
  mock_data "aws_partition" {
    defaults = { partition = "aws" }
  }

  mock_data "aws_caller_identity" {
    defaults = { account_id = "111111111111" }
  }

  mock_data "aws_region" {
    defaults = { region = "af-south-1" }
  }

  # Each resource's ARN, in the shape AWS gives it, for the resources that refer to it.
  mock_resource "aws_kms_key" {
    defaults = { arn = "arn:aws:kms:af-south-1:111111111111:key/00000000-0000-0000-0000-000000000000" }
  }

  mock_resource "aws_iam_role" {
    defaults = { arn = "arn:aws:iam::111111111111:role/mock" }
  }

  mock_resource "aws_cloudwatch_log_group" {
    defaults = { arn = "arn:aws:logs:af-south-1:111111111111:log-group:mock" }
  }

  mock_resource "aws_msk_configuration" {
    defaults = { arn = "arn:aws:kafka:af-south-1:111111111111:configuration/mock/00000000-0000-0000-0000-000000000000-1" }
  }

  mock_resource "aws_msk_cluster" {
    defaults = { arn = "arn:aws:kafka:af-south-1:111111111111:cluster/mock/00000000-0000-0000-0000-000000000000-1" }
  }

  mock_resource "aws_wafv2_web_acl" {
    defaults = { arn = "arn:aws:wafv2:af-south-1:111111111111:regional/webacl/mock/00000000-0000-0000-0000-000000000000" }
  }

  mock_resource "aws_secretsmanager_secret" {
    defaults = { arn = "arn:aws:secretsmanager:af-south-1:111111111111:secret:mock-AbCdEf" }
  }

  mock_resource "aws_launch_template" {
    defaults = { id = "lt-0123456789abcdef0" }
  }

  # Every policy document would otherwise be random text, which IAM resources refuse even when mocked.
  mock_data "aws_iam_policy_document" {
    defaults = { json = "{\"Version\":\"2012-10-17\",\"Statement\":[]}" }
  }

  override_resource {
    target = module.registry.aws_ecr_repository.this
    values = { repository_url = "111111111111.dkr.ecr.af-south-1.amazonaws.com/dispute-portal-test/dispute-portal-api" }
  }

  override_resource {
    target = module.postgres.aws_db_instance.this
    values = {
      address            = "dispute-portal-test.abc123.af-south-1.rds.amazonaws.com"
      master_user_secret = [{ secret_arn = "arn:aws:secretsmanager:af-south-1:111111111111:secret:rds-admin", kms_key_id = "", secret_status = "active" }]
    }
  }

  override_resource {
    target = module.kafka.aws_msk_cluster.this
    values = {
      arn                          = "arn:aws:kafka:af-south-1:111111111111:cluster/mock/00000000-0000-0000-0000-000000000000-1"
      bootstrap_brokers_sasl_scram = "b-1.test.kafka.af-south-1.amazonaws.com:9096,b-2.test.kafka.af-south-1.amazonaws.com:9096"
    }
  }
}

mock_provider "random" {}

variables {
  name                    = "dispute-portal-test"
  region                  = "af-south-1"
  zone_ids                = ["afs1-az1", "afs1-az2", "afs1-az3"]
  high_availability       = true
  deletion_protection     = true
  backup_retention_days   = 14
  log_retention_days      = 365
  kubernetes_version      = "1.36"
  node_instance_types     = ["m7i.large"]
  node_min                = 3
  node_max                = 6
  database_instance_class = "db.m8g.large"
  kafka_instance_type     = "kafka.m7g.large"
  sign_in                 = { authority = "https://login.example.co.za/realms/disputes", client_id = "dispute-portal-gateway" }
  sign_in_client_secret   = "test-only-client-secret-value"
  core_banking_address    = "https://core-banking.example.co.za"
  messaging_address       = "https://messaging.example.co.za"
  messaging_provider_key  = "test-only-messaging-key-value"
  malware_scanner_address = "clamav.security.svc.cluster.local:3310"
}

run "the_chart_values_match_what_was_built" {
  command = apply

  assert {
    condition     = yamldecode(output.helm_values).signIn.authority == "https://login.example.co.za/realms/disputes" && yamldecode(output.helm_values).signIn.clientId == "dispute-portal-gateway" && yamldecode(output.helm_values).signIn.dataProtection.existingClaim == "dispute-portal-gateway-keys"
    error_message = "The chart must be given the identity provider and the shared key store for sessions."
  }

  assert {
    condition     = yamldecode(output.helm_values).externalSecrets.enabled && yamldecode(output.helm_values).externalSecrets.applicationKey == "dispute-portal-test/application" && yamldecode(output.helm_values).externalSecrets.ownerKey == "dispute-portal-test/owner"
    error_message = "The chart must fill its Secrets from the secrets Terraform writes, by their names."
  }

  assert {
    condition     = yamldecode(output.helm_values).coreBanking.address == "https://core-banking.example.co.za"
    error_message = "The chart must be given the core banking endpoint."
  }

  assert {
    condition     = yamldecode(output.helm_values).evidence.clamAv == "clamav.security.svc.cluster.local:3310"
    error_message = "The chart must be given the malware scanner."
  }

  assert {
    condition     = yamldecode(output.helm_values).messaging.address == "https://messaging.example.co.za"
    error_message = "The chart must be given the messaging gateway."
  }

  assert {
    condition     = yamldecode(output.helm_values).image.registry == "111111111111.dkr.ecr.af-south-1.amazonaws.com/dispute-portal-test"
    error_message = "image.registry must keep the environment's prefix, so the chart finds <registry>/dispute-portal-<service>."
  }

  assert {
    condition     = yamldecode(output.helm_values).database.host == "dispute-portal-test.abc123.af-south-1.rds.amazonaws.com" && yamldecode(output.helm_values).database.sslMode == "VerifyFull"
    error_message = "The chart must reach the RDS instance and verify its certificate."
  }

  assert {
    condition     = yamldecode(output.helm_values).kafka.sasl.users.worker == "dispute-portal-test-worker" && yamldecode(output.helm_values).kafka.sasl.users.notifications == "dispute-portal-test-notifications"
    error_message = "Each service must log in to Kafka as its own SCRAM user, named as the secrets module names them."
  }

  assert {
    condition     = yamldecode(output.helm_values).networkPolicy.gatewayFrom[0].ipBlock.cidr == "10.20.0.0/22" && yamldecode(output.helm_values).networkPolicy.databasePeers[0].ipBlock.cidr == "10.20.240.0/22"
    error_message = "The chart's network policies must name the load balancer's and the data tier's ranges."
  }

  assert {
    condition     = alltrue([for subnet in module.network.public_subnet_ids : subnet != ""]) && length(module.network.data_subnet_ids) == 3
    error_message = "Three data subnets, one per zone, for three Kafka brokers."
  }
}
