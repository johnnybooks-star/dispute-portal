variable "name" {
  description = "Instance identifier, for example dispute-portal-prod."
  type        = string
}

variable "vpc_id" {
  description = "The VPC."
  type        = string
}

variable "subnet_ids" {
  description = "The data subnets."
  type        = list(string)
}

variable "client_security_group_id" {
  description = "The only security group allowed in: the Kubernetes cluster's."
  type        = string
}

variable "engine_version" {
  description = "PostgreSQL major version; RDS applies minor versions in the maintenance window."
  type        = string
  default     = "18"
}

variable "instance_class" {
  description = "Instance class."
  type        = string
  default     = "db.m8g.large"
}

variable "storage_gib" {
  description = "Storage at creation."
  type        = number
  default     = 50
}

variable "max_storage_gib" {
  description = "Storage autoscaling ceiling."
  type        = number
  default     = 500
}

variable "multi_az" {
  description = "A standby in another zone. On in production."
  type        = bool
  default     = true
}

variable "backup_retention_days" {
  description = "Point-in-time recovery window."
  type        = number
  default     = 14

  validation {
    condition     = var.backup_retention_days >= 7
    error_message = "Keep at least seven days of backups."
  }
}

variable "deletion_protection" {
  description = "Refuse to delete the instance. On in production."
  type        = bool
  default     = true
}

variable "data_key_arn" {
  description = "KMS key for storage, Performance Insights and the administrator's secret."
  type        = string
}

variable "logs_key_arn" {
  description = "KMS key for the log groups."
  type        = string
}

variable "log_retention_days" {
  description = "How long the PostgreSQL logs are kept."
  type        = number
  default     = 365
}
