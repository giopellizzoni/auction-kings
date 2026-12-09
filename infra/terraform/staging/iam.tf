# No IAM role or policy is defined here. The three workload roles (ECS execution, ECS task and the Cognito
# post-confirmation Lambda) and the GitHub Actions deploy role live in infra/terraform/staging-bootstrap, applied by
# an administrator (ADR-014): the deploy that runs this configuration can pass those roles, never create or change one.
# Their ARNs are built from their names in locals.tf.

data "aws_caller_identity" "current" {}
