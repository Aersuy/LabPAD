variable "project_id" {
  description = "Google Cloud project that holds the environment."
  type        = string
}

variable "name" {
  description = "Name prefix of every resource."
  type        = string
  default     = "labpad"
}

# us-central1: one of the three regions where an e2-micro VM is Always Free.
variable "region" {
  type    = string
  default = "us-central1"
}

variable "zone" {
  type    = string
  default = "us-central1-a"
}

variable "github_repository" {
  description = "owner/name of the GitHub repository whose workflows may deploy (Workload Identity Federation)."
  type        = string
  default     = "Aersuy/LabPAD"
}

variable "deploy_branches" {
  description = "Branches whose pushes may deploy."
  type        = list(string)
  default     = ["master", "lab4"]
}

# The smallest sizes: the whole environment is 2 VMs, 1 Cloud SQL, 1 Memorystore.
variable "machine_type" {
  type    = string
  default = "e2-micro"
}

variable "db_tier" {
  type    = string
  default = "db-f1-micro"
}

variable "subnet_cidr" {
  type    = string
  default = "10.40.0.0/24"
}
