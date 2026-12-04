# One VPC with one subnet. The managed services (Cloud SQL, Memorystore) live in
# Google's own network and are reached by private IP through private service access
# (a peering), so neither has a public address.
resource "google_compute_network" "main" {
  name                    = "${var.name}-vpc"
  auto_create_subnetworks = false
  depends_on              = [google_project_service.apis]
}

resource "google_compute_subnetwork" "main" {
  name                     = "${var.name}-subnet"
  network                  = google_compute_network.main.id
  ip_cidr_range            = var.subnet_cidr
  region                   = var.region
  private_ip_google_access = true
}

resource "google_compute_global_address" "private_services" {
  name          = "${var.name}-private-services"
  purpose       = "VPC_PEERING"
  address_type  = "INTERNAL"
  prefix_length = 20
  network       = google_compute_network.main.id
}

resource "google_service_networking_connection" "private_services" {
  network                 = google_compute_network.main.id
  service                 = "servicenetworking.googleapis.com"
  reserved_peering_ranges = [google_compute_global_address.private_services.name]
  # Destroying the peering before Cloud SQL is gone fails; abandoning it lets
  # terraform destroy finish (the network deletion removes it anyway).
  deletion_policy = "ABANDON"
}

# --- Firewall: who may talk to whom ------------------------------------------------
# Nothing on the VMs is reachable from the internet. The public HTTPS entry is Cloud
# Run, which reaches nginx through the VPC; SSH only through Identity-Aware Proxy.

resource "google_compute_firewall" "iap_ssh" {
  name          = "${var.name}-allow-iap-ssh"
  network       = google_compute_network.main.id
  description   = "SSH only through IAP (gcloud compute ssh --tunnel-through-iap): deployments and operators"
  source_ranges = ["35.235.240.0/20"]
  target_tags   = [var.name]
  allow {
    protocol = "tcp"
    ports    = ["22"]
  }
}

resource "google_compute_firewall" "gateway_to_edge" {
  name          = "${var.name}-allow-gateway-to-edge"
  network       = google_compute_network.main.id
  description   = "nginx on the edge VM, from the Cloud Run gateway (Direct VPC egress uses subnet addresses)"
  source_ranges = [var.subnet_cidr]
  target_tags   = ["edge"]
  allow {
    protocol = "tcp"
    ports    = ["80"]
  }
}

resource "google_compute_firewall" "edge_to_warehouse" {
  name        = "${var.name}-allow-edge-to-warehouse"
  network     = google_compute_network.main.id
  description = "Warehouse nodes dw-1..dw-3, from the proxy and the MCP server only"
  source_tags = ["edge"]
  target_tags = ["warehouse"]
  allow {
    protocol = "tcp"
    ports    = ["7001-7003"]
  }
}
