output "bucket_name" {
  description = "The evidence bucket, for the chart's evidence.bucket."
  value       = aws_s3_bucket.evidence.bucket
}

output "api_role_arn" {
  description = "The API's role for documents."
  value       = aws_iam_role.api.arn
}
