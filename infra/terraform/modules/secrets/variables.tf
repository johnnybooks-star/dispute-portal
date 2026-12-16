variable "name" {
  description = "Prefix for the secrets' names, for example dispute-portal-prod."
  type        = string
}

variable "data_key_arn" {
  description = "KMS key the secrets are encrypted with. MSK requires a customer-managed key for SCRAM secrets."
  type        = string
}

variable "sign_in_client_secret" {
  description = "The gateway's client secret at the bank's identity provider. Given, not generated: the identity provider issues it."
  type        = string
  sensitive   = true
  ephemeral   = true

  validation {
    condition     = length(var.sign_in_client_secret) >= 16
    error_message = "sign_in_client_secret looks too short to be a real client secret."
  }
}

variable "messaging_provider_key" {
  description = "The notifications service's key at the bank's messaging gateway. Given, not generated: the messaging team issues it."
  type        = string
  sensitive   = true
  ephemeral   = true

  validation {
    condition     = length(var.messaging_provider_key) >= 16
    error_message = "messaging_provider_key looks too short to be a real key."
  }
}

variable "rotation" {
  description = "Raise by one to generate and write every credential again (then re-run the bootstrap to set them)."
  type        = number
  default     = 1
}
