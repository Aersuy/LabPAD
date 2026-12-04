# Part 4: the whole Google Cloud environment of the system, as code (ADR 0012).
#
#   terraform init && terraform apply -var project_id=<project>
#
# creates it from nothing, terraform destroy removes it. The state is kept locally
# (terraform.tfstate, ignored by git): one student, one environment.
terraform {
  required_version = ">= 1.6"

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 6.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }
}

provider "google" {
  project = var.project_id
  region  = var.region
  zone    = var.zone

  # Every resource that takes labels carries these: the billing report can show what
  # this project costs.
  default_labels = {
    project    = var.name
    managed-by = "terraform"
  }
}

data "google_project" "current" {}

# The APIs this environment uses. A new project has almost none of them enabled.
locals {
  services = [
    "compute.googleapis.com",
    "sqladmin.googleapis.com",
    "redis.googleapis.com",
    "artifactregistry.googleapis.com",
    "run.googleapis.com",
    "secretmanager.googleapis.com",
    "servicenetworking.googleapis.com",
    "iam.googleapis.com",
    "iamcredentials.googleapis.com",
    "sts.googleapis.com",
    "iap.googleapis.com",
    "logging.googleapis.com",
    "oslogin.googleapis.com",
    "cloudresourcemanager.googleapis.com",
  ]
}

resource "google_project_service" "apis" {
  for_each           = toset(local.services)
  service            = each.key
  disable_on_destroy = false
}
