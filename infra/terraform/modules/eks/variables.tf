variable "name" {
  description = "Cluster name, for example dispute-portal-prod."
  type        = string
}

variable "region" {
  description = "AWS region, for the Secrets Manager condition on the data key."
  type        = string
}

variable "kubernetes_version" {
  description = "Kubernetes minor version. The chart needs 1.30 or later."
  type        = string
  default     = "1.36"
}

variable "subnet_ids" {
  description = "The app subnets, for the control plane's network interfaces and the nodes."
  type        = list(string)
}

variable "public_access_cidrs" {
  description = "Ranges that may reach the Kubernetes API from the internet. Empty keeps the endpoint private."
  type        = list(string)
  default     = []

  validation {
    condition     = !contains(var.public_access_cidrs, "0.0.0.0/0")
    error_message = "The Kubernetes API is never open to the whole internet."
  }
}

variable "private_access_cidrs" {
  description = "The bank's network ranges (over a Transit Gateway or VPN) that may reach the private Kubernetes API."
  type        = list(string)
  default     = []
}

variable "bootstrap_secret_arns" {
  description = "Secrets the one-off bootstrap pod may read: the database administrator's, the owner's and the services'."
  type        = list(string)
}

variable "data_key_arn" {
  description = "KMS key for Kubernetes secrets and for reading the application's secrets."
  type        = string
}

variable "logs_key_arn" {
  description = "KMS key for the control plane's log group."
  type        = string
}

variable "log_retention_days" {
  description = "How long control-plane logs are kept."
  type        = number
  default     = 365
}

variable "node_instance_types" {
  description = "Instance types for the default node group."
  type        = list(string)
  default     = ["m7i.large"]
}

variable "node_min" {
  description = "Fewest nodes; at least one per zone in production."
  type        = number
  default     = 3
}

variable "node_max" {
  description = "Most nodes the group may grow to."
  type        = number
  default     = 6
}

variable "node_disk_gib" {
  description = "Root volume size per node."
  type        = number
  default     = 50
}

variable "admin_role_arns" {
  description = "IAM roles given cluster-admin access through EKS access entries."
  type        = list(string)
  default     = []
}

variable "readable_secret_arns" {
  description = "Secrets Manager secrets the External Secrets Operator may read."
  type        = list(string)
}
