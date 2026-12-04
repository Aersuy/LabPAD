# The public HTTPS entry point: a Cloud Run service (a managed container platform)
# running Caddy as a pass-through to nginx on the edge VM. Cloud Run terminates TLS
# with a Google certificate, which a Claude custom connector requires, scales to zero
# when idle, and reaches the VM by its private address (Direct VPC egress), so the VM
# exposes nothing to the internet. Layered load balancing (PAD L3.1):
# Cloud Run -> nginx -> smart proxy -> nodes.
resource "google_cloud_run_v2_service" "gateway" {
  name                = "${var.name}-gateway"
  location            = var.region
  ingress             = "INGRESS_TRAFFIC_ALL"
  deletion_protection = false

  template {
    scaling {
      min_instance_count = 0
      max_instance_count = 2 # a public endpoint on a free budget: this caps what abuse can cost
    }

    vpc_access {
      network_interfaces {
        network    = google_compute_network.main.id
        subnetwork = google_compute_subnetwork.main.id
      }
      egress = "PRIVATE_RANGES_ONLY"
    }

    containers {
      image   = "docker.io/library/caddy:2.8.4"
      command = ["caddy"]
      args = [
        "reverse-proxy",
        "--from", ":8080",
        "--to", "${google_compute_instance.edge.network_interface[0].network_ip}:80",
      ]
      ports {
        container_port = 8080
      }
      resources {
        limits = {
          cpu    = "1"
          memory = "256Mi"
        }
        cpu_idle = true
      }
    }
  }

  depends_on = [google_project_service.apis]
}

# Anyone may call it: it is the public API. Authentication is the application's job
# (the MCP endpoint has its token; /admin is refused by nginx).
resource "google_cloud_run_v2_service_iam_member" "public" {
  name     = google_cloud_run_v2_service.gateway.name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}
