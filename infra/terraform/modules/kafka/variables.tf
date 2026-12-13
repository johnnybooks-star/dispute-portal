variable "name" {
  description = "Cluster name, for example dispute-portal-prod."
  type        = string
}

variable "vpc_id" {
  description = "The VPC."
  type        = string
}

variable "subnet_ids" {
  description = "The data subnets, one broker in each."
  type        = list(string)

  validation {
    condition     = length(var.subnet_ids) == 3
    error_message = "Three subnets in three zones: with replication 3 and min.insync.replicas 2, a zone can fail."
  }
}

variable "client_security_group_id" {
  description = "The only security group allowed in: the Kubernetes cluster's."
  type        = string
}

variable "kafka_version" {
  description = "MSK Kafka version, in KRaft mode."
  type        = string
  default     = "4.1.x"
}

variable "instance_type" {
  description = "Broker instance type."
  type        = string
  default     = "kafka.m7g.large"
}

variable "volume_gib" {
  description = "Storage per broker."
  type        = number
  default     = 100
}

variable "require_acls" {
  description = "Deny any user an operation no ACL allows. Off only until the bootstrap has written the ACLs (README)."
  type        = bool
  default     = true
}

variable "scram_secret_arns" {
  description = "The AmazonMSK_ secrets holding the SCRAM users."
  type        = list(string)
}

variable "data_key_arn" {
  description = "KMS key for the brokers' storage."
  type        = string
}

variable "logs_key_arn" {
  description = "KMS key for the broker log group."
  type        = string
}

variable "log_retention_days" {
  description = "How long broker logs are kept."
  type        = number
  default     = 365
}
