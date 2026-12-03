# Amazon API Gateway (HTTP API): the public HTTPS entry point. It terminates TLS with
# an AWS certificate, which a Claude custom connector requires, and forwards every
# request to nginx on the edge instance (layered load balancing, PAD L3.1).
resource "aws_apigatewayv2_api" "main" {
  name          = "${var.project}-api"
  protocol_type = "HTTP"
  description   = "Public HTTPS entry point of LabPAD (warehouse API and MCP server)"
}

resource "aws_apigatewayv2_integration" "edge" {
  api_id               = aws_apigatewayv2_api.main.id
  integration_type     = "HTTP_PROXY"
  integration_method   = "ANY"
  integration_uri      = "http://${aws_eip.edge.public_dns}/{proxy}"
  timeout_milliseconds = 29000
}

resource "aws_apigatewayv2_integration" "edge_root" {
  api_id             = aws_apigatewayv2_api.main.id
  integration_type   = "HTTP_PROXY"
  integration_method = "ANY"
  integration_uri    = "http://${aws_eip.edge.public_dns}/"
}

resource "aws_apigatewayv2_route" "proxy" {
  api_id    = aws_apigatewayv2_api.main.id
  route_key = "ANY /{proxy+}"
  target    = "integrations/${aws_apigatewayv2_integration.edge.id}"
}

resource "aws_apigatewayv2_route" "root" {
  api_id    = aws_apigatewayv2_api.main.id
  route_key = "ANY /"
  target    = "integrations/${aws_apigatewayv2_integration.edge_root.id}"
}

resource "aws_apigatewayv2_stage" "default" {
  api_id      = aws_apigatewayv2_api.main.id
  name        = "$default"
  auto_deploy = true

  # A public endpoint on a free-tier budget: throttling caps what abuse can cost.
  default_route_settings {
    throttling_burst_limit = 50
    throttling_rate_limit  = 20
  }
}
