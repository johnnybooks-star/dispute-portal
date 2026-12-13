# State in S3, encrypted, with S3's own lock file (no DynamoDB table). Each environment has its own bucket, in its own
# account. The bucket is created once by the account baseline, with versioning and public access blocked; it is the
# one thing this code cannot create.
terraform {
  backend "s3" {
    bucket       = "dispute-portal-terraform-state-prod"
    key          = "prod/terraform.tfstate"
    region       = "af-south-1"
    encrypt      = true
    use_lockfile = true
  }
}
