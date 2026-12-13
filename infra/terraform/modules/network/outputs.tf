output "vpc_id" {
  description = "The VPC."
  value       = aws_vpc.this.id
}

output "public_subnet_ids" {
  description = "Subnets for the internet-facing load balancer."
  value       = aws_subnet.public[*].id
}

output "app_subnet_ids" {
  description = "Subnets for the Kubernetes nodes and pods."
  value       = aws_subnet.app[*].id
}

output "data_subnet_ids" {
  description = "Subnets for PostgreSQL and Kafka."
  value       = aws_subnet.data[*].id
}

output "public_cidr" {
  description = "One range covering the public subnets: where the load balancer connects from, for the chart's gatewayFrom."
  value       = cidrsubnet(var.cidr, 6, 0)
}

output "data_cidr" {
  description = "One range covering the data subnets, for the chart's database and Kafka peers."
  value       = cidrsubnet(var.cidr, 6, 60)
}
