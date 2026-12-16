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

variable "sign_in" {
  description = "The bank's identity provider for staff and client sign-in: its issuer (https) and this portal's client id. See ADR-0025."
  type = object({
    authority = string
    client_id = string
  })

  validation {
    condition     = startswith(var.sign_in.authority, "https://") && length(var.sign_in.client_id) > 0
    error_message = "sign_in.authority is the identity provider's https issuer, and sign_in.client_id is required."
  }
}

variable "sign_in_client_secret" {
  description = "The gateway's client secret at the identity provider, written to Secrets Manager only (set TF_VAR_sign_in_client_secret)."
  type        = string
  sensitive   = true
  ephemeral   = true
}

variable "messaging_provider_key" {
  description = "The notifications service's key at the messaging gateway, written to Secrets Manager only (set TF_VAR_messaging_provider_key)."
  type        = string
  sensitive   = true
  ephemeral   = true
}

variable "messaging_address" {
  description = "The bank's messaging gateway for this environment, over TLS, which delivers the client's SMS and push messages. See ADR-0029."
  type        = string

  validation {
    condition     = startswith(var.messaging_address, "https://")
    error_message = "messaging_address must use https: messages carry a client's dispute reference."
  }
}

variable "evidence_retention_days" {
  description = "How long each supporting document is locked in compliance mode. See ADR-0030."
  type        = number
  default     = 2557
}

variable "malware_scanner_address" {
  description = "The ClamAV daemon the API scans documents with, as host:port, run by the bank's security team. See ADR-0030."
  type        = string

  validation {
    condition     = can(regex("^[A-Za-z0-9.-]+:[0-9]+$", var.malware_scanner_address))
    error_message = "malware_scanner_address must be host:port, for example clamav.security.svc.cluster.local:3310."
  }
}

variable "gateway_keys_claim" {
  description = "A ReadWriteMany PersistentVolumeClaim (EFS) in the cluster where gateway pods share the keys for session cookies."
  type        = string
  default     = "dispute-portal-gateway-keys"
}

variable "core_banking_address" {
  description = "The bank's core banking gRPC endpoint for this environment, over TLS. See ADR-0027."
  type        = string

  validation {
    condition     = startswith(var.core_banking_address, "https://")
    error_message = "core_banking_address must use https: transactions are personal data."
  }
}
