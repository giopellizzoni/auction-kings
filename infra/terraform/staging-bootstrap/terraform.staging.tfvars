# Bootstrap values - committed, no secrets. Passed by hand: terraform plan -var-file=terraform.staging.tfvars
# `dns` must match infra/terraform/staging/terraform.staging.tfvars.

environment = "staging"
aws_region  = "us-east-1"

github = {
  repo = "repo:giopellizzoni/auction-kings:*"
}

# The hosted zone of pellizzonicode.com, which exists outside Terraform.
dns = {
  zone_id      = "Z04287503L2YY8MQCIIT7"
  api_hostname = "staging-api.pellizzonicode.com"
}
