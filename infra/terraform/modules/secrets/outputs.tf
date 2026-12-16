output "application_secret_arn" {
  description = "The services' credentials, for the External Secrets Operator."
  value       = aws_secretsmanager_secret.application.arn
}

output "application_secret_name" {
  description = "The services' credentials by name, for the chart's externalSecrets.applicationKey."
  value       = aws_secretsmanager_secret.application.name
}

output "owner_secret_name" {
  description = "The schema owner's password by name, for the chart's externalSecrets.ownerKey."
  value       = aws_secretsmanager_secret.owner.name
}

output "owner_secret_arn" {
  description = "The schema owner's password, for the External Secrets Operator (the chart's secrets.ownerSecret)."
  value       = aws_secretsmanager_secret.owner.arn
}

output "kafka_scram_secret_arns" {
  description = "The Kafka SCRAM users, for MSK."
  value       = [for secret in aws_secretsmanager_secret.kafka : secret.arn]
}

output "kafka_admin_secret_arn" {
  description = "The Kafka admin user, for the bootstrap only."
  value       = aws_secretsmanager_secret.kafka["admin"].arn
}

output "kafka_users" {
  description = "The Kafka user names, for the chart's kafka.sasl.users and the bootstrap's ACLs."
  value       = { for user in keys(aws_secretsmanager_secret.kafka) : user => "${var.name}-${user}" }
}
