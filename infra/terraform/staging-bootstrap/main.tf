# Staging bootstrap (ADR-014): the identity GitHub Actions deploys staging with, the ceiling on the roles that
# deploy creates, and the API's TLS certificate.
#
# Apply this root ONLY by hand, with an administrator's credentials (docs/runbook.md, "Staging bootstrap").
# No workflow runs it, and the deploy role it defines has no permission to change itself, to touch this state or
# to read the key below.

terraform {
  required_version = ">= 1.7"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.75.0"
    }
  }

  # Same bucket as the staging root, under a key the deploy role cannot reach (its state access ends at "staging/").
  backend "s3" {
    bucket         = "auction-kings-terraform-state"
    key            = "staging-bootstrap/terraform.tfstate"
    region         = "us-east-1"
    dynamodb_table = "auction-kings-terraform-locks"
    encrypt        = true
  }
}

provider "aws" {
  region = var.aws_region

  default_tags {
    tags = {
      Project     = "auction-kings"
      Environment = var.environment
      ManagedBy   = "terraform"
    }
  }
}
