# TLS certificate of the staging API (ADR-013, ADR-014). It is issued and kept by infra/terraform/staging-bootstrap,
# which a teardown of staging never touches, so this root only looks it up. The exact hostname keeps it from ever
# matching another certificate of the account. It fails the plan when the bootstrap has not been applied.

data "aws_acm_certificate" "api" {
  domain      = var.dns.api_hostname
  types       = ["AMAZON_ISSUED"]
  statuses    = ["ISSUED"]
  most_recent = true
}
