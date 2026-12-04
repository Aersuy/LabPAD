# Two Compute Engine VMs (IaaS, the base task): the edge (nginx, proxy, MCP server)
# and the warehouse (three nodes). Configured at boot by the startup script
# (startup.sh.tftpl): Docker, the compose plugin, swap, and the instance settings the
# deploy script reads. The application itself arrives later, from CD, over IAP SSH.

locals {
  registry = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}"
  vm_settings = {
    project_id = var.project_id
    region     = var.region
    registry   = local.registry
    name       = var.name
  }
}

resource "google_compute_instance" "warehouse" {
  name         = "${var.name}-warehouse"
  machine_type = var.machine_type
  zone         = var.zone
  tags         = [var.name, "warehouse"]

  boot_disk {
    initialize_params {
      image = "debian-cloud/debian-12"
      size  = 20
      type  = "pd-standard"
    }
  }

  network_interface {
    subnetwork = google_compute_subnetwork.main.id
    # An external address only to reach the internet (images, packages); the
    # firewall admits nothing from outside except SSH from IAP.
    access_config {}
  }

  service_account {
    email  = google_service_account.vm.email
    scopes = ["cloud-platform"]
  }

  metadata = {
    enable-oslogin = "TRUE"
    startup-script = templatefile("${path.module}/startup.sh.tftpl", merge(local.vm_settings, {
      role           = "warehouse"
      warehouse_host = ""
      redis_endpoint = ""
    }))
  }

  allow_stopping_for_update = true
  depends_on                = [google_project_iam_member.vm]
}

resource "google_compute_instance" "edge" {
  name         = "${var.name}-edge"
  machine_type = var.machine_type
  zone         = var.zone
  tags         = [var.name, "edge"]

  boot_disk {
    initialize_params {
      image = "debian-cloud/debian-12"
      size  = 20
      type  = "pd-standard"
    }
  }

  network_interface {
    subnetwork = google_compute_subnetwork.main.id
    access_config {}
  }

  service_account {
    email  = google_service_account.vm.email
    scopes = ["cloud-platform"]
  }

  metadata = {
    enable-oslogin = "TRUE"
    startup-script = templatefile("${path.module}/startup.sh.tftpl", merge(local.vm_settings, {
      role           = "edge"
      warehouse_host = google_compute_instance.warehouse.network_interface[0].network_ip
      redis_endpoint = "${google_redis_instance.main.host}:${google_redis_instance.main.port}"
    }))
  }

  allow_stopping_for_update = true
  depends_on                = [google_project_iam_member.vm]
}
