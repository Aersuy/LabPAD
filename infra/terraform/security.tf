# Who may talk to whom. Only port 80 of the edge instance is open to the internet
# (API Gateway calls it); there is no SSH anywhere, the instances are reached with
# SSM Session Manager.

resource "aws_security_group" "edge" {
  name        = "${var.project}-edge"
  description = "nginx entry point: HTTP from API Gateway"
  vpc_id      = aws_vpc.main.id

  ingress {
    description = "HTTP (API Gateway forwards HTTPS requests here)"
    from_port   = 80
    to_port     = 80
    protocol    = "tcp"
    cidr_blocks = ["0.0.0.0/0"]
  }

  egress {
    from_port   = 0
    to_port     = 0
    protocol    = "-1"
    cidr_blocks = ["0.0.0.0/0"]
  }
}

resource "aws_security_group" "warehouse" {
  name        = "${var.project}-warehouse"
  description = "Warehouse nodes: reachable from the edge instance only"
  vpc_id      = aws_vpc.main.id

  ingress {
    description     = "dw-1..dw-3 from the proxy and the MCP server"
    from_port       = 7001
    to_port         = 7003
    protocol        = "tcp"
    security_groups = [aws_security_group.edge.id]
  }

  egress {
    from_port   = 0
    to_port     = 0
    protocol    = "-1"
    cidr_blocks = ["0.0.0.0/0"]
  }
}

resource "aws_security_group" "database" {
  name        = "${var.project}-database"
  description = "RDS PostgreSQL: from the warehouse nodes only"
  vpc_id      = aws_vpc.main.id

  ingress {
    description     = "PostgreSQL from the warehouse instance"
    from_port       = 5432
    to_port         = 5432
    protocol        = "tcp"
    security_groups = [aws_security_group.warehouse.id]
  }
}

resource "aws_security_group" "cache" {
  name        = "${var.project}-cache"
  description = "ElastiCache Redis: from the proxy only"
  vpc_id      = aws_vpc.main.id

  ingress {
    description     = "Redis from the edge instance"
    from_port       = 6379
    to_port         = 6379
    protocol        = "tcp"
    security_groups = [aws_security_group.edge.id]
  }
}
