output "registry" {
  description = "The registry and prefix, for the chart's image.registry."
  # The API's repository URL without its own name. (Splitting on "/dispute-portal-" would be wrong: the prefix,
  # for example dispute-portal-prod, contains it too.)
  value = trimsuffix(aws_ecr_repository.this["api"].repository_url, "/dispute-portal-api")
}
