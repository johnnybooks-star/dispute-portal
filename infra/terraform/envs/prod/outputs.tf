output "cluster_name" {
  description = "The EKS cluster."
  value       = module.platform.cluster_name
}

output "database_admin_secret_arn" {
  description = "Where RDS keeps the administrator's password, for the bootstrap only."
  value       = module.platform.database_admin_secret_arn
}

output "application_secret_arn" {
  description = "The services' credentials in Secrets Manager."
  value       = module.platform.application_secret_arn
}

output "owner_secret_arn" {
  description = "The schema owner's password in Secrets Manager."
  value       = module.platform.owner_secret_arn
}

output "web_acl_arn" {
  description = "The WAF web ACL for the gateway's load balancer."
  value       = module.platform.web_acl_arn
}

output "helm_values" {
  description = "The chart's values for this environment."
  value       = module.platform.helm_values
}
