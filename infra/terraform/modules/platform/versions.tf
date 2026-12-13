# This module creates nothing itself; the modules it calls do. It still names their providers, so the tests in tests/
# can replace them with mocks (terraform test), and so a caller sees in one place what it must configure.
terraform {
  required_version = ">= 1.11"

  required_providers {
    # tflint-ignore: terraform_unused_required_providers
    aws = {
      source  = "hashicorp/aws"
      version = ">= 6.0"
    }
    # tflint-ignore: terraform_unused_required_providers
    random = {
      source  = "hashicorp/random"
      version = ">= 3.9"
    }
  }
}
