# TLS certificate of the staging API (ADR-013, moved here by ADR-014). It lives in this root so that a teardown of
# staging keeps it (a public ACM certificate costs nothing) and so that the deploy role never needs permission to
# request or delete certificates. It covers this one name and is separate from any other certificate in the account.
# ACM validates it through a DNS record in the domain's zone.

resource "aws_acm_certificate" "api" {
  domain_name       = var.dns.api_hostname
  validation_method = "DNS"

  tags = {
    Name = "${local.name_prefix}-api-cert"
  }

  lifecycle {
    create_before_destroy = true
    prevent_destroy       = true
  }
}

# Waits until ACM has issued the certificate, so the apply ends with a certificate the staging root can find.
resource "aws_acm_certificate_validation" "api" {
  certificate_arn         = aws_acm_certificate.api.arn
  validation_record_fqdns = [aws_route53_record.api_certificate_validation.fqdn]
}
