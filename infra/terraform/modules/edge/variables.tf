variable "name" {
  description = "Name of the web ACL, for example dispute-portal-prod."
  type        = string
}

variable "requests_per_five_minutes" {
  description = "Requests one address may make in five minutes before it is blocked."
  type        = number
  default     = 2000
}

variable "logs_key_arn" {
  description = "KMS key for the WAF log group."
  type        = string
}

variable "log_retention_days" {
  description = "How long WAF logs are kept."
  type        = number
  default     = 365
}
