variable "name" {
  description = "Name prefix, for example dispute-portal-prod."
  type        = string
}

variable "region" {
  description = "AWS region, for the S3 endpoint's service name."
  type        = string
}

variable "zone_ids" {
  description = "The three Availability Zone IDs to use, for example afs1-az1 to afs1-az3 in Cape Town."
  type        = list(string)

  validation {
    condition     = length(var.zone_ids) == 3
    error_message = "Three zones: Kafka keeps three replicas and needs two to accept a write."
  }
}

variable "cidr" {
  description = "The VPC's address range. A /16; the tiers' ranges are fixed inside it."
  type        = string
  default     = "10.20.0.0/16"

  validation {
    condition     = can(cidrhost(var.cidr, 0)) && endswith(var.cidr, "/16")
    error_message = "cidr must be a /16, so every tier's range fits."
  }
}

variable "nat_gateway_per_zone" {
  description = "One NAT gateway per zone (production) or one in total (cheaper, for non-production)."
  type        = bool
  default     = true
}

variable "logs_key_arn" {
  description = "KMS key for the flow logs."
  type        = string
}

variable "log_retention_days" {
  description = "How long flow logs are kept."
  type        = number
  default     = 365
}
