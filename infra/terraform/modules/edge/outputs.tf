output "web_acl_arn" {
  description = "The web ACL, for the AWS Load Balancer Controller to attach to the gateway's load balancer."
  value       = aws_wafv2_web_acl.this.arn
}
