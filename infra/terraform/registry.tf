# Container registry (ADR 0011): the images built by CI, one per service.
resource "google_artifact_registry_repository" "images" {
  repository_id = var.name
  location      = var.region
  format        = "DOCKER"
  description   = "LabPAD service images (data-warehouse, reverse-proxy, warehouse-mcp)"

  # The free tier gives 0.5 GB: keep the last ten versions of each image.
  cleanup_policy_dry_run = false
  cleanup_policies {
    id     = "keep-last-10"
    action = "KEEP"
    most_recent_versions {
      keep_count = 10
    }
  }
  cleanup_policies {
    id     = "delete-older"
    action = "DELETE"
    condition {
      older_than = "86400s"
    }
  }
  depends_on = [google_project_service.apis]
}

# Secrets the VMs read at deploy time (deploy/deploy.sh), so no secret is in the
# repository, in an image or in the VM metadata.
resource "random_password" "mcp_token" {
  length  = 40
  special = false # a URL segment
}

resource "google_secret_manager_secret" "db_connection" {
  secret_id = "${var.name}-db-connection"
  replication {
    auto {}
  }
  depends_on = [google_project_service.apis]
}

resource "google_secret_manager_secret_version" "db_connection" {
  secret      = google_secret_manager_secret.db_connection.id
  secret_data = "Host=${google_sql_database_instance.main.private_ip_address};Port=5432;Database=${google_sql_database.labpad.name};Username=${google_sql_user.labpad.name};Password=${random_password.db.result};SSL Mode=Require"
}

resource "google_secret_manager_secret" "mcp_token" {
  secret_id = "${var.name}-mcp-token"
  replication {
    auto {}
  }
  depends_on = [google_project_service.apis]
}

resource "google_secret_manager_secret_version" "mcp_token" {
  secret      = google_secret_manager_secret.mcp_token.id
  secret_data = random_password.mcp_token.result
}
