# Configuration and secrets the instances read at deploy time (deploy/deploy.sh), so
# no secret is in the repository, in an image or in the user data.

resource "random_password" "mcp_token" {
  length  = 40
  special = false # a URL segment
}

resource "aws_ssm_parameter" "db_connection" {
  name  = "/${var.project}/db-connection"
  type  = "SecureString"
  value = "Host=${aws_db_instance.main.address};Port=5432;Database=${aws_db_instance.main.db_name};Username=${aws_db_instance.main.username};Password=${random_password.db.result};SSL Mode=Require"
}

resource "aws_ssm_parameter" "mcp_token" {
  name  = "/${var.project}/mcp-token"
  type  = "SecureString"
  value = random_password.mcp_token.result
}

# Read by tools/cloud/deploy.sh (locally or in CD), which has no Terraform state.
resource "aws_ssm_parameter" "deploy_bucket" {
  name  = "/${var.project}/deploy-bucket"
  type  = "String"
  value = aws_s3_bucket.releases.bucket
}

resource "aws_ssm_parameter" "public_url" {
  name  = "/${var.project}/public-url"
  type  = "String"
  value = aws_apigatewayv2_api.main.api_endpoint
}
