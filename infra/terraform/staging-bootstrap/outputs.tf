output "deploy_role_arn" {
  description = "ARN of the deploy role. The AWS_STAGING_DEPLOY_ROLE_ARN secret of the repository holds this value."
  value       = aws_iam_role.github_actions_deploy.arn
}

output "workload_boundary_arn" {
  description = "ARN of the permissions boundary every staging workload role must carry."
  value       = aws_iam_policy.workload_boundary.arn
}

output "api_certificate_arn" {
  description = "ARN of the issued API certificate (the staging root finds it by domain name)."
  value       = aws_acm_certificate_validation.api.certificate_arn
}
