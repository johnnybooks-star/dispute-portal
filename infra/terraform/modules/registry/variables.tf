variable "name" {
  description = "Prefix for the repositories, for example dispute-portal-prod."
  type        = string
}

variable "data_key_arn" {
  description = "KMS key for the images."
  type        = string
}

variable "keep_images" {
  description = "How many images to keep per repository, so a rollback target is always there."
  type        = number
  default     = 30
}
