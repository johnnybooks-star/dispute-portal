variable "name" {
  description = "Prefix for every resource name."
  type        = string
}

variable "data_key_arn" {
  description = "The customer-managed KMS key for data at rest; documents are encrypted with it."
  type        = string
}

variable "retention_days" {
  description = "How long every document is locked against change and deletion, in compliance mode. Seven years by default."
  type        = number
  default     = 2557

  validation {
    condition     = var.retention_days >= 1825
    error_message = "retention_days must be at least five years (1825 days): records of a dispute are kept that long at least."
  }
}

variable "cluster_name" {
  description = "The EKS cluster whose API pods get access to the bucket through Pod Identity."
  type        = string
}

variable "namespace" {
  description = "The namespace the chart is installed in."
  type        = string
  default     = "disputes"
}

variable "api_service_account" {
  description = "The API's service account, as the chart names it (<release>-api)."
  type        = string
  default     = "dispute-portal-api"
}
