# Every credential the application uses, generated here and written to Secrets Manager without ever entering
# Terraform's state or plan: the values are ephemeral (made for one run and forgotten) and the secrets take them
# through write-only arguments. They are written when first created, and again only when `rotation` is raised, which
# writes every one of them in the same run so the Kafka passwords stay identical on both sides.
#
# - <name>/application: the Kubernetes Secret the chart reads (through the External Secrets Operator), one key each,
#   including the gateway's sign-in client secret, which the identity provider issues and is passed in, not generated.
# - <name>/owner: the schema owner's password, read only by the migration jobs (the chart's secrets.ownerSecret).
# - AmazonMSK_<name>_<user>: the Kafka SCRAM users MSK reads (the prefix is MSK's rule).

ephemeral "random_password" "database" {
  for_each = toset(["owner", "api", "worker", "notifications", "maintenance"])

  length = 32
  # The chart passes passwords as PGPASSWORD, so any character would do; letters and digits keep them easy to type.
  special = false
}

ephemeral "random_password" "kafka" {
  for_each = toset(["worker", "notifications", "admin"])

  length  = 32
  special = false
}

# The audit fingerprint key: 32 random bytes, as 64 hex characters.
ephemeral "random_bytes" "audit_key" {
  length = 32
}

# The key the gateway signs the identity it sends the API with, shared by those two only. 32 random bytes as hex.
ephemeral "random_bytes" "identity_key" {
  length = 32
}

resource "aws_secretsmanager_secret" "application" {
  # checkov:skip=CKV2_AWS_57:Rotation is the rotation variable plus the bootstrap (README); rotation functions are not built yet
  name                    = "${var.name}/application"
  description             = "Credentials for the dispute portal's services, read into Kubernetes by the External Secrets Operator"
  kms_key_id              = var.data_key_arn
  recovery_window_in_days = 30
}

resource "aws_secretsmanager_secret_version" "application" {
  secret_id = aws_secretsmanager_secret.application.id
  secret_string_wo = jsonencode({
    "api-password"                 = ephemeral.random_password.database["api"].result
    "worker-password"              = ephemeral.random_password.database["worker"].result
    "notifications-password"       = ephemeral.random_password.database["notifications"].result
    "maintenance-password"         = ephemeral.random_password.database["maintenance"].result
    "audit-fingerprint-key"        = ephemeral.random_bytes.audit_key.hex
    "identity-signing-key"         = ephemeral.random_bytes.identity_key.hex
    "kafka-worker-password"        = ephemeral.random_password.kafka["worker"].result
    "kafka-notifications-password" = ephemeral.random_password.kafka["notifications"].result
    "signin-client-secret"         = var.sign_in_client_secret
    "messaging-provider-key"       = var.messaging_provider_key
  })
  secret_string_wo_version = var.rotation
}

resource "aws_secretsmanager_secret" "owner" {
  # checkov:skip=CKV2_AWS_57:Rotation is the rotation variable plus the bootstrap (README); rotation functions are not built yet
  name                    = "${var.name}/owner"
  description             = "The disputes schema owner's password, for the migration jobs only"
  kms_key_id              = var.data_key_arn
  recovery_window_in_days = 30
}

resource "aws_secretsmanager_secret_version" "owner" {
  secret_id                = aws_secretsmanager_secret.owner.id
  secret_string_wo         = jsonencode({ "owner-password" = ephemeral.random_password.database["owner"].result })
  secret_string_wo_version = var.rotation
}

resource "aws_secretsmanager_secret" "kafka" {
  # checkov:skip=CKV2_AWS_57:Rotation is the rotation variable plus the bootstrap (README); rotation functions are not built yet
  for_each = toset(["worker", "notifications", "admin"])

  name                    = "AmazonMSK_${var.name}_${each.value}"
  description             = "Kafka SCRAM user ${var.name}-${each.value}"
  kms_key_id              = var.data_key_arn
  recovery_window_in_days = 30
}

resource "aws_secretsmanager_secret_version" "kafka" {
  for_each = aws_secretsmanager_secret.kafka

  secret_id = each.value.id
  secret_string_wo = jsonencode({
    username = "${var.name}-${each.key}"
    password = ephemeral.random_password.kafka[each.key].result
  })
  secret_string_wo_version = var.rotation
}
