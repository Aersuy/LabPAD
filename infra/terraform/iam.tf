# Two identities, no keys anywhere:
#  - the VMs: a service account that can pull images, write and read logs and read
#    the two secrets, nothing else;
#  - the GitHub Actions pipeline: a service account impersonated through Workload
#    Identity Federation, only from this repository and the deploy branches.

resource "google_service_account" "vm" {
  account_id   = "${var.name}-vm"
  display_name = "LabPAD VMs"
  depends_on   = [google_project_service.apis]
}

resource "google_project_iam_member" "vm" {
  for_each = toset([
    "roles/logging.logWriter", # gcplogs driver
    "roles/logging.viewer",    # the MCP server's get_recent_logs
    "roles/monitoring.metricWriter",
  ])
  project = var.project_id
  role    = each.key
  member  = "serviceAccount:${google_service_account.vm.email}"
}

resource "google_artifact_registry_repository_iam_member" "vm_pull" {
  repository = google_artifact_registry_repository.images.name
  location   = var.region
  role       = "roles/artifactregistry.reader"
  member     = "serviceAccount:${google_service_account.vm.email}"
}

resource "google_secret_manager_secret_iam_member" "vm_secrets" {
  for_each = {
    db  = google_secret_manager_secret.db_connection.id
    mcp = google_secret_manager_secret.mcp_token.id
  }
  secret_id = each.value
  role      = "roles/secretmanager.secretAccessor"
  member    = "serviceAccount:${google_service_account.vm.email}"
}

# --- GitHub Actions (CD) ----------------------------------------------------------

resource "google_iam_workload_identity_pool" "github" {
  workload_identity_pool_id = "${var.name}-github"
  display_name              = "GitHub Actions"
  depends_on                = [google_project_service.apis]
}

resource "google_iam_workload_identity_pool_provider" "github" {
  workload_identity_pool_id          = google_iam_workload_identity_pool.github.workload_identity_pool_id
  workload_identity_pool_provider_id = "github-actions"
  display_name                       = "GitHub Actions OIDC"

  attribute_mapping = {
    "google.subject"       = "assertion.sub"
    "attribute.repository" = "assertion.repository"
    "attribute.ref"        = "assertion.ref"
  }
  # Only pushes to the deploy branches of this repository: a fork or a pull request
  # cannot obtain a token.
  attribute_condition = "assertion.repository == '${var.github_repository}' && assertion.ref in [${join(", ", [for b in var.deploy_branches : "'refs/heads/${b}'"])}]"

  oidc {
    issuer_uri = "https://token.actions.githubusercontent.com"
  }
}

resource "google_service_account" "deploy" {
  account_id   = "${var.name}-deploy"
  display_name = "LabPAD GitHub Actions deployer"
}

resource "google_service_account_iam_member" "deploy_from_github" {
  service_account_id = google_service_account.deploy.name
  role               = "roles/iam.workloadIdentityUser"
  member             = "principalSet://iam.googleapis.com/${google_iam_workload_identity_pool.github.name}/attribute.repository/${var.github_repository}"
}

resource "google_artifact_registry_repository_iam_member" "deploy_push" {
  repository = google_artifact_registry_repository.images.name
  location   = var.region
  role       = "roles/artifactregistry.writer"
  member     = "serviceAccount:${google_service_account.deploy.email}"
}

# Deploying = SSH through IAP with OS Login, as root (sudo) on the project's VMs.
resource "google_project_iam_member" "deploy" {
  for_each = toset([
    "roles/compute.osAdminLogin",
    "roles/iap.tunnelResourceAccessor",
    "roles/compute.viewer",
  ])
  project = var.project_id
  role    = each.key
  member  = "serviceAccount:${google_service_account.deploy.email}"
}

# SSH to a VM that runs as a service account requires acting as that account.
resource "google_service_account_iam_member" "deploy_acts_as_vm" {
  service_account_id = google_service_account.vm.name
  role               = "roles/iam.serviceAccountUser"
  member             = "serviceAccount:${google_service_account.deploy.email}"
}
