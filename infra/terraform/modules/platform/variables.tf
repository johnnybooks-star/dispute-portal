variable "name" {
  description = "Name of the environment's resources, for example dispute-portal-prod."
  type        = string
}

variable "region" {
  description = "AWS region."
  type        = string
}

variable "zone_ids" {
  description = "The three Availability Zone IDs, for example afs1-az1, afs1-az2 and afs1-az3."
  type        = list(string)
}

variable "vpc_cidr" {
  description = "The VPC's /16. The chart's network policies use the ranges inside it."
  type        = string
  default     = "10.20.0.0/16"
}

variable "high_availability" {
  description = "A NAT gateway per zone and a standby database in another zone. On in production."
  type        = bool
}

variable "deletion_protection" {
  description = "Refuse to delete the database. On in production."
  type        = bool
}

variable "backup_retention_days" {
  description = "The database's point-in-time recovery window."
  type        = number
}

variable "log_retention_days" {
  description = "How long every log group keeps its logs."
  type        = number
}

variable "kubernetes_version" {
  description = "Kubernetes minor version."
  type        = string
}

variable "kubernetes_api_cidrs" {
  description = "Ranges that may reach the Kubernetes API from the internet. Empty keeps it private."
  type        = list(string)
  default     = []
}

variable "kubernetes_private_cidrs" {
  description = "The bank's network ranges that may reach the private Kubernetes API (over a Transit Gateway or VPN)."
  type        = list(string)
  default     = []
}

variable "admin_role_arns" {
  description = "IAM roles given cluster-admin access."
  type        = list(string)
  default     = []
}

variable "node_instance_types" {
  description = "Instance types for the Kubernetes nodes."
  type        = list(string)
}

variable "node_min" {
  description = "Fewest Kubernetes nodes."
  type        = number
}

variable "node_max" {
  description = "Most Kubernetes nodes."
  type        = number
}

variable "database_instance_class" {
  description = "RDS instance class."
  type        = string
}

variable "kafka_instance_type" {
  description = "MSK broker instance type."
  type        = string
}

variable "kafka_require_acls" {
  description = "Deny Kafka operations no ACL allows. Off only for the first apply, until the bootstrap writes the ACLs."
  type        = bool
  default     = true
}

variable "credential_rotation" {
  description = "Raise by one to generate every application credential again."
  type        = number
  default     = 1
}
