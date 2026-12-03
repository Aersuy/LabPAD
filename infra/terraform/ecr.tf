# Container registry (ADR 0011): one repository per service image built by CI.
locals {
  images = ["data-warehouse", "reverse-proxy", "warehouse-mcp"]
}

resource "aws_ecr_repository" "service" {
  for_each             = toset(local.images)
  name                 = "${var.project}/${each.key}"
  image_tag_mutability = "MUTABLE" # "latest" moves; every release is also tagged with its commit
  force_delete         = true

  image_scanning_configuration {
    scan_on_push = true
  }
}

# The free tier gives 500 MB of storage: keep the last ten images of each service.
resource "aws_ecr_lifecycle_policy" "service" {
  for_each   = aws_ecr_repository.service
  repository = each.value.name
  policy = jsonencode({
    rules = [{
      rulePriority = 1
      description  = "keep the last 10 images"
      selection = {
        tagStatus   = "any"
        countType   = "imageCountMoreThan"
        countNumber = 10
      }
      action = { type = "expire" }
    }]
  })
}

# Release bundles (compose files, nginx.conf, deploy.sh), one folder per commit.
resource "aws_s3_bucket" "releases" {
  bucket        = "${var.project}-releases-${data.aws_caller_identity.current.account_id}-${var.region}"
  force_destroy = true
}

resource "aws_s3_bucket_public_access_block" "releases" {
  bucket                  = aws_s3_bucket.releases.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_lifecycle_configuration" "releases" {
  bucket = aws_s3_bucket.releases.id
  rule {
    id     = "expire-old-releases"
    status = "Enabled"
    filter {}
    expiration {
      days = 30
    }
  }
}
