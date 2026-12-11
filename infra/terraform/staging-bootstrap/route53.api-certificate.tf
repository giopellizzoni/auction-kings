# Validation record of the API certificate, in the domain's hosted zone. The zone exists independently of staging
# and is referenced by id only (var.dns.zone_id): Terraform does not manage it, so nothing here can delete it.
# The alias record of the API itself stays in the staging root.

# The certificate covers a single name, so it has exactly one validation option.
resource "aws_route53_record" "api_certificate_validation" {
  zone_id = var.dns.zone_id
  name    = one(aws_acm_certificate.api.domain_validation_options).resource_record_name
  type    = one(aws_acm_certificate.api.domain_validation_options).resource_record_type
  records = [one(aws_acm_certificate.api.domain_validation_options).resource_record_value]
  ttl     = 60

  # ACM reuses the same validation record for a name, so one left behind by an interrupted run is taken over.
  allow_overwrite = true
}
