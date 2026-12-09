# DNS alias of the staging API in the domain's hosted zone (ADR-013). The zone exists independently of staging and
# is referenced by id only (var.dns.zone_id): Terraform does not manage it, so a teardown cannot delete it.
# The certificate's validation record belongs to infra/terraform/staging-bootstrap.

resource "aws_route53_record" "api" {
  zone_id = var.dns.zone_id
  name    = var.dns.api_hostname
  type    = "A"

  alias {
    name                   = aws_lb.api.dns_name
    zone_id                = aws_lb.api.zone_id
    evaluate_target_health = true
  }
}
