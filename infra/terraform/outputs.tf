output "public_url" {
  description = "HTTPS entry point (API Gateway): the warehouse API, e.g. <url>/messages"
  value       = aws_apigatewayv2_api.main.api_endpoint
}

output "mcp_url" {
  description = "URL of the Claude custom connector. Secret: anyone with it can use the MCP tools."
  value       = "${aws_apigatewayv2_api.main.api_endpoint}/mcp/${random_password.mcp_token.result}"
  sensitive   = true
}

output "github_deploy_role_arn" {
  description = "Role the GitHub Actions CD job assumes (goes into deploy/aws-target.env)"
  value       = aws_iam_role.github_deploy.arn
}

output "region" {
  value = var.region
}

output "edge_instance_id" {
  value = aws_instance.edge.id
}

output "warehouse_instance_id" {
  value = aws_instance.warehouse.id
}

output "edge_public_ip" {
  value = aws_eip.edge.public_ip
}

output "registry" {
  value = local.registry
}

output "rds_endpoint" {
  value = aws_db_instance.main.address
}

output "redis_endpoint" {
  value = aws_elasticache_cluster.main.cache_nodes[0].address
}

output "log_group" {
  value = aws_cloudwatch_log_group.app.name
}
