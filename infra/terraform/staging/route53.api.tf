# DNS records of the staging API in the domain's hosted zone (ADR-013). The zone exists independently of staging and
# is referenced by id only (var.dns.zone_id): Terraform does not manage it, so a teardown cannot delete it.
# Deliberately no data "aws_route53_zone": `terraform import` reads data sources, and the deploy-role re-adoption in
# infra-staging.yml runs before the role is granted any Route 53 permission.

# The certificate covers a single name, so it has exactly one validation option. one() instead of the usual for_each:
# `terraform import` rejects a for_each over a certificate that does not exist yet, which is the state after a teardown.
resource "aws_route53_record" "api_certificate_validation" {
  zone_id = var.dns.zone_id
  name    = one(aws_acm_certificate.api.domain_validation_options).resource_record_name
  type    = one(aws_acm_certificate.api.domain_validation_options).resource_record_type
  records = [one(aws_acm_certificate.api.domain_validation_options).resource_record_value]
  ttl     = 60

  # ACM reuses the same validation record for a name, so one left behind by an interrupted run is taken over.
  allow_overwrite = true

  depends_on = [aws_iam_role_policy.github_actions_tls]
}

resource "aws_route53_record" "api" {
  zone_id = var.dns.zone_id
  name    = var.dns.api_hostname
  type    = "A"

  alias {
    name                   = aws_lb.api.dns_name
    zone_id                = aws_lb.api.zone_id
    evaluate_target_health = true
  }

  depends_on = [aws_iam_role_policy.github_actions_tls]
}
