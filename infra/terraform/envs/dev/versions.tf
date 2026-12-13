# The AWS provider is pinned exactly here; every provider, random included, is pinned by hash in .terraform.lock.hcl.
terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "6.75.0"
    }
  }
}
