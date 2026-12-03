# Part 4: the whole AWS environment of the system, as code (ADR 0012).
#
#   terraform init && terraform apply
#
# creates it from nothing, terraform destroy removes it. The state is kept locally
# (terraform.tfstate, ignored by git): one student, one environment.
terraform {
  required_version = ">= 1.6"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }
}

provider "aws" {
  region = var.region

  # Every resource carries these tags: the deploy script finds the instances by them,
  # and the billing console can show what this project costs.
  default_tags {
    tags = {
      Project   = var.project
      ManagedBy = "terraform"
    }
  }
}

data "aws_caller_identity" "current" {}
data "aws_availability_zones" "available" {
  state = "available"
}
