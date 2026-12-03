variable "project" {
  description = "Name prefix of every resource."
  type        = string
  default     = "labpad"
}

variable "region" {
  description = "AWS region. Frankfurt is the closest to Chisinau."
  type        = string
  default     = "eu-central-1"
}

variable "github_repository" {
  description = "owner/name of the GitHub repository whose workflows may deploy (OIDC)."
  type        = string
  default     = "Aersuy/LabPAD"
}

variable "deploy_branches" {
  description = "Branches whose pushes may deploy."
  type        = list(string)
  default     = ["master", "lab4"]
}

# Free tier eligible sizes. The whole environment is: 2 EC2, 1 RDS, 1 ElastiCache node.
variable "instance_type" {
  type    = string
  default = "t3.micro"
}

variable "db_instance_class" {
  type    = string
  default = "db.t4g.micro"
}

variable "cache_node_type" {
  type    = string
  default = "cache.t3.micro"
}

variable "vpc_cidr" {
  type    = string
  default = "10.40.0.0/16"
}
