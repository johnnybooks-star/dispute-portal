# tflint for every module and environment: Terraform's recommended rules plus AWS's own (invalid instance types,
# deprecated arguments and the like). Run from this folder: tflint --init && tflint --recursive.
config {
  call_module_type = "local"
}

plugin "terraform" {
  enabled = true
  preset  = "all"
}

plugin "aws" {
  enabled = true
  version = "0.50.0"
  source  = "github.com/terraform-linters/tflint-ruleset-aws"
}
