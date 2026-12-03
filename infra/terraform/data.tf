# The managed services that replace the containers of part 3 (ADR 0009, 0010):
#   SQLite file on a shared volume -> Amazon RDS for PostgreSQL
#   redis:7-alpine container       -> Amazon ElastiCache for Redis

resource "random_password" "db" {
  length  = 32
  special = false # it goes into a connection string, where ; = and quotes have a meaning
}

resource "aws_db_subnet_group" "main" {
  name       = "${var.project}-db"
  subnet_ids = aws_subnet.public[*].id
}

resource "aws_db_instance" "main" {
  identifier     = "${var.project}-db"
  engine         = "postgres"
  engine_version = "16"
  instance_class = var.db_instance_class

  allocated_storage = 20
  storage_type      = "gp2"
  storage_encrypted = true

  db_name  = "labpad"
  username = "labpad"
  password = random_password.db.result

  db_subnet_group_name   = aws_db_subnet_group.main.name
  vpc_security_group_ids = [aws_security_group.database.id]
  publicly_accessible    = false
  multi_az               = false

  backup_retention_period    = 1
  auto_minor_version_upgrade = true
  apply_immediately          = true

  # A lab environment: destroy must not leave a paid snapshot behind.
  skip_final_snapshot = true
  deletion_protection = false
}

resource "aws_elasticache_subnet_group" "main" {
  name       = "${var.project}-cache"
  subnet_ids = aws_subnet.public[*].id
}

# One node, as in part 3 (a cache, nothing persisted). The default parameter group
# already evicts with volatile-lru, the policy ADR 0008 relies on: the invalidation
# generation, the only key without an expiry, is never the one evicted.
resource "aws_elasticache_cluster" "main" {
  cluster_id           = "${var.project}-cache"
  engine               = "redis"
  engine_version       = "7.1"
  node_type            = var.cache_node_type
  num_cache_nodes      = 1
  port                 = 6379
  parameter_group_name = "default.redis7"
  subnet_group_name    = aws_elasticache_subnet_group.main.name
  security_group_ids   = [aws_security_group.cache.id]
  apply_immediately    = true
}

# Logs of every container (awslogs driver), read by the MCP server's get_recent_logs.
resource "aws_cloudwatch_log_group" "app" {
  name              = "/${var.project}/app"
  retention_in_days = 7
}
