output "address" {
  description = "Host name for the chart's database.host."
  value       = aws_db_instance.this.address
}

output "admin_secret_arn" {
  description = "Secrets Manager secret RDS keeps the administrator's password in, for the bootstrap only."
  value       = aws_db_instance.this.master_user_secret[0].secret_arn
}
