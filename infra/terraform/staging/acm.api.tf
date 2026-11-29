# TLS certificate of the staging API (ADR-013). Terraform requests it on every provisioning and ACM validates it
# through a DNS record in the domain's zone. It is separate from any other certificate in the account.

resource "aws_acm_certificate" "api" {
  domain_name       = var.dns.api_hostname
  validation_method = "DNS"

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-api-cert"
  })

  depends_on = [aws_iam_role_policy.github_actions_tls]

  lifecycle {
    create_before_destroy = true
  }
}

# Waits until ACM has issued the certificate, so the HTTPS listener never gets a pending one.
resource "aws_acm_certificate_validation" "api" {
  certificate_arn         = aws_acm_certificate.api.arn
  validation_record_fqdns = [aws_route53_record.api_certificate_validation.fqdn]

  depends_on = [aws_iam_role_policy.github_actions_tls]
}
