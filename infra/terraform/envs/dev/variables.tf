variable "account_id" {
  description = "The AWS account this environment lives in. Terraform refuses to run against any other."
  type        = string

  validation {
    condition     = can(regex("^[0-9]{12}$", var.account_id))
    error_message = "account_id is a 12-digit AWS account id."
  }
}

variable "admin_role_arns" {
  description = "IAM roles (for example the platform team's SSO role) given cluster-admin access."
  type        = list(string)
  default     = []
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

variable "kafka_require_acls" {
  description = "Deny Kafka operations no ACL allows. Set false for the first apply only (README, bootstrap)."
  type        = bool
  default     = true
}

variable "credential_rotation" {
  description = "Raise by one to generate every application credential again."
  type        = number
  default     = 1
}

variable "sign_in_authority" {
  description = "The bank's identity provider issuer for this environment, for example https://login.bank.example/realms/disputes."
  type        = string
}

variable "sign_in_client_id" {
  description = "This portal's client id at the identity provider."
  type        = string
  default     = "dispute-portal-gateway"
}

variable "sign_in_client_secret" {
  description = "The gateway's client secret at the identity provider. Set TF_VAR_sign_in_client_secret; it goes to Secrets Manager only."
  type        = string
  sensitive   = true
  ephemeral   = true
}

variable "core_banking_address" {
  description = "The bank's core banking gRPC endpoint for this environment, for example https://core-banking.bank.example."
  type        = string
}

variable "messaging_address" {
  description = "The bank's messaging gateway for this environment, for example https://messaging.bank.example."
  type        = string
}

variable "messaging_provider_key" {
  description = "The notifications service's key at the messaging gateway. Set TF_VAR_messaging_provider_key; it goes to Secrets Manager only."
  type        = string
  sensitive   = true
  ephemeral   = true
}

variable "malware_scanner_address" {
  description = "The ClamAV daemon that scans supporting documents in this environment, as host:port."
  type        = string
}
