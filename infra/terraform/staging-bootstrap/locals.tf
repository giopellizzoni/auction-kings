data "aws_caller_identity" "current" {}

locals {
  name_prefix = "auction-kings-${var.environment}"
  account_id  = data.aws_caller_identity.current.account_id

  # The GitHub OIDC provider exists outside Terraform; only its ARN is needed, for the trust policy.
  github_oidc_provider_arn = "arn:aws:iam::${local.account_id}:oidc-provider/token.actions.githubusercontent.com"

  # The three workload roles of iam.workload-roles.tf, the only ones the deploy role can pass to a service.
  # The staging root builds the same ARNs from the same names (locals.tf there).
  role_arn_prefix = "arn:aws:iam::${local.account_id}:role/${local.name_prefix}"
  ecs_role_arns = [
    "${local.role_arn_prefix}-ecs-execution",
    "${local.role_arn_prefix}-ecs-task",
  ]
  lambda_role_arn = "${local.role_arn_prefix}-cognito-post-confirmation"

  deploy_role_name = "${local.name_prefix}-github-deploy"
  deploy_role_arn  = "${local.role_arn_prefix}-github-deploy"

  # The deploy role's DNS/certificate policy (iam.deploy-role.tf). Its ARN is known from its name, so the role's own
  # policies can name it before it exists.
  deploy_dns_policy_name = "${local.name_prefix}-deploy-dns"
  deploy_dns_policy_arn  = "arn:aws:iam::${local.account_id}:policy/${local.deploy_dns_policy_name}"

  # Deterministic by name: the staging root derives the ARN of the boundary instead of reading this state.
  workload_boundary_name = "${local.name_prefix}-workload-boundary"
  workload_boundary_arn  = "arn:aws:iam::${local.account_id}:policy/${local.workload_boundary_name}"
}
