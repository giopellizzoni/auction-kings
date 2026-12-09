variable "environment" {
  description = "Deployment environment name."
  type        = string
  nullable    = false
}

variable "aws_region" {
  description = "AWS region for all resources."
  type        = string
  nullable    = false
}

variable "github" {
  description = "GitHub OIDC subject the deploy role trusts."
  type = object({
    repo = string
  })
}

variable "dns" {
  description = "Public DNS of the API: id of the existing Route 53 hosted zone (not managed here) and the API's hostname in it. Keep it equal to the `dns` of the staging root."
  type = object({
    zone_id      = string
    api_hostname = string
  })
  nullable = false
}
