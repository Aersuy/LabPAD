# The managed services that replace the containers of part 3 (ADR 0009, 0010):
#   SQLite file on a shared volume -> Cloud SQL for PostgreSQL
#   redis:7-alpine container       -> Memorystore for Redis

resource "random_password" "db" {
  length  = 32
  special = false # it goes into a connection string, where ; = and quotes have a meaning
}

resource "google_sql_database_instance" "main" {
  name             = "${var.name}-db"
  database_version = "POSTGRES_16"
  region           = var.region

  settings {
    # PostgreSQL 16 defaults to Enterprise Plus, which has no shared-core tier.
    edition           = "ENTERPRISE"
    tier              = var.db_tier
    availability_type = "ZONAL"
    disk_type         = "PD_HDD"
    disk_size         = 10
    disk_autoresize   = false

    ip_configuration {
      ipv4_enabled    = false # no public address at all
      private_network = google_compute_network.main.id
      ssl_mode        = "ENCRYPTED_ONLY"
    }

    backup_configuration {
      enabled = false # a lab environment; the data is recreated by using the system
    }

    user_labels = { project = var.name }
  }

  # A lab environment: terraform destroy must be able to remove it.
  deletion_protection = false
  depends_on          = [google_service_networking_connection.private_services]
}

resource "google_sql_database" "labpad" {
  name     = "labpad"
  instance = google_sql_database_instance.main.name
}

resource "google_sql_user" "labpad" {
  name     = "labpad"
  instance = google_sql_database_instance.main.name
  password = random_password.db.result
}

# One node, as in part 3 (a cache, nothing persisted). Memorystore's default
# maxmemory-policy is volatile-lru, the policy ADR 0008 relies on: the invalidation
# generation, the only key without an expiry, is never the one evicted.
resource "google_redis_instance" "main" {
  name               = "${var.name}-cache"
  tier               = "BASIC"
  memory_size_gb     = 1
  region             = var.region
  redis_version      = "REDIS_7_2"
  authorized_network = google_compute_network.main.id
  connect_mode       = "PRIVATE_SERVICE_ACCESS"
  depends_on         = [google_service_networking_connection.private_services]
}
