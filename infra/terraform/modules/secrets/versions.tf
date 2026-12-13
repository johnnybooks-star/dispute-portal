terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = ">= 6.0"
    }
    random = {
      source = "hashicorp/random"
      # Ephemeral random_bytes first appeared in 3.9.
      version = ">= 3.9"
    }
  }
}
