variable "name" {
  description = "Prefix for the repositories, for example dispute-portal-prod."
  type        = string
}

variable "data_key_arn" {
  description = "KMS key for the images."
  type        = string
}
