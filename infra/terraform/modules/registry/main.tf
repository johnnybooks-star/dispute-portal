# One private image repository per service. Tags cannot be moved once pushed, and the chart deploys by digest anyway,
# so what runs is exactly what CI scanned. Images are scanned when pushed and encrypted with the data key; untagged
# images and all but the most recent releases are removed.

resource "aws_ecr_repository" "this" {
  for_each = toset(["gateway", "api", "worker", "notifications"])

  name                 = "${var.name}/dispute-portal-${each.value}"
  image_tag_mutability = "IMMUTABLE"

  image_scanning_configuration {
    scan_on_push = true
  }

  encryption_configuration {
    encryption_type = "KMS"
    kms_key         = var.data_key_arn
  }

  tags = { cost-category = "enablement" }
}

resource "aws_ecr_lifecycle_policy" "this" {
  for_each = aws_ecr_repository.this

  repository = each.value.name
  policy = jsonencode({
    rules = [
      {
        rulePriority = 1
        description  = "Remove untagged images after a week"
        selection    = { tagStatus = "untagged", countType = "sinceImagePushed", countUnit = "days", countNumber = 7 }
        action       = { type = "expire" }
      },
      {
        rulePriority = 2
        description  = "Keep the most recent releases"
        selection    = { tagStatus = "any", countType = "imageCountMoreThan", countNumber = var.keep_images }
        action       = { type = "expire" }
      },
    ]
  })
}
