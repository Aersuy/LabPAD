output "public_url" {
  description = "HTTPS entry point (Cloud Run): the warehouse API, e.g. <url>/messages"
  value       = google_cloud_run_v2_service.gateway.uri
}

output "mcp_url" {
  description = "URL of the Claude custom connector. Secret: anyone with it can use the MCP tools."
  value       = "${google_cloud_run_v2_service.gateway.uri}/mcp/${random_password.mcp_token.result}"
  sensitive   = true
}

output "workload_identity_provider" {
  description = "Goes into deploy/gcp-target.env, for the GitHub Actions auth step"
  value       = google_iam_workload_identity_pool_provider.github.name
}

output "deploy_service_account" {
  value = google_service_account.deploy.email
}

output "project_id" {
  value = var.project_id
}

output "region" {
  value = var.region
}

output "zone" {
  value = var.zone
}

output "registry" {
  value = local.registry
}

output "db_private_ip" {
  value = google_sql_database_instance.main.private_ip_address
}

output "redis_endpoint" {
  value = "${google_redis_instance.main.host}:${google_redis_instance.main.port}"
}
