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
