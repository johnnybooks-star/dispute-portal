output "cluster_name" {
  description = "The EKS cluster."
  value       = aws_eks_cluster.this.name
}

output "cluster_endpoint" {
  description = "The Kubernetes API endpoint."
  value       = aws_eks_cluster.this.endpoint
}

output "cluster_security_group_id" {
  description = "The security group EKS gives the control plane and the managed nodes; the database and Kafka allow it in."
  value       = aws_eks_cluster.this.vpc_config[0].cluster_security_group_id
}
