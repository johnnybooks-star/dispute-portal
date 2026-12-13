variable "name" {
  description = "Prefix for the secrets' names, for example dispute-portal-prod."
  type        = string
}

variable "data_key_arn" {
  description = "KMS key the secrets are encrypted with. MSK requires a customer-managed key for SCRAM secrets."
  type        = string
}

variable "rotation" {
  description = "Raise by one to generate and write every credential again (then re-run the bootstrap to set them)."
  type        = number
  default     = 1
}
