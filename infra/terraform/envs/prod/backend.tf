# State in S3, encrypted, with S3's own lock file (no DynamoDB table). The bucket is created once, by hand or by an
# account-baseline stack, with versioning and public access blocked; it is the one thing this code cannot create.
terraform {
  backend "s3" {
    bucket       = "dispute-portal-terraform-state"
    key          = "prod/terraform.tfstate"
    region       = "af-south-1"
    encrypt      = true
    use_lockfile = true
  }
}
