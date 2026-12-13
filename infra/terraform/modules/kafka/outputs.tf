output "bootstrap_brokers" {
  description = "SASL/SCRAM over TLS bootstrap servers, for the chart's kafka.bootstrapServers."
  value       = aws_msk_cluster.this.bootstrap_brokers_sasl_scram
}
