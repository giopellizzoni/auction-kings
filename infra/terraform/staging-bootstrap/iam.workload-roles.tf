# ----- Workload roles of the staging root -----
# Defined here, not in the staging root, because IAM cannot restrict what trust policy CreateRole receives: a deploy
# allowed to create roles could create one that an outside principal assumes (issue #240, ADR-014). The deploy role
# can only pass these three to ECS and Lambda. The staging root builds their ARNs from the same names (locals.tf there).
#
# They are created before the resources they use, so the policies name those resources instead of referencing them.
# All three carry the boundary of iam.workload-boundary.tf.

locals {
  secret_arn_prefix = "arn:aws:secretsmanager:${var.aws_region}:${local.account_id}:secret:/auction-kings/${var.environment}"
  queue_arn_prefix  = "arn:aws:sqs:${var.aws_region}:${local.account_id}:${local.name_prefix}"
}

# ----- ECS Task Execution Role -----
# Used by the ECS agent to pull images and push logs.

resource "aws_iam_role" "ecs_execution" {
  name                 = "${local.name_prefix}-ecs-execution"
  permissions_boundary = aws_iam_policy.workload_boundary.arn

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "ecs-tasks.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_role_policy_attachment" "ecs_execution_managed" {
  role       = aws_iam_role.ecs_execution.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AmazonECSTaskExecutionRolePolicy"
}

# Allow the execution role to read secrets so ECS can inject them as env vars. Secrets Manager appends '-' and six
# random characters to the name in the ARN.
resource "aws_iam_role_policy" "ecs_execution_secrets" {
  name = "read-${var.environment}-secrets"
  role = aws_iam_role.ecs_execution.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Action = ["secretsmanager:GetSecretValue"]
      Resource = [
        "${local.secret_arn_prefix}/db-password-??????",
        "${local.secret_arn_prefix}/redis-auth-??????",
        "${local.secret_arn_prefix}/mediatr-license-??????",
      ]
    }]
  })
}

# ----- ECS Task Role -----
# Assumed by the running application container for runtime AWS API calls.

resource "aws_iam_role" "ecs_task" {
  name                 = "${local.name_prefix}-ecs-task"
  permissions_boundary = aws_iam_policy.workload_boundary.arn

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "ecs-tasks.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_role_policy" "ecs_task_sqs" {
  name = "sqs-bid-events"
  role = aws_iam_role.ecs_task.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Action = [
        "sqs:SendMessage",
        "sqs:ReceiveMessage",
        "sqs:DeleteMessage",
        "sqs:GetQueueAttributes",
        "sqs:GetQueueUrl",
      ]
      Resource = [
        "${local.queue_arn_prefix}-bid-events",
        "${local.queue_arn_prefix}-bid-events-dlq",
      ]
    }]
  })
}

# ----- Lambda role of the Cognito post-confirmation trigger -----

resource "aws_iam_role" "cognito_post_confirmation" {
  name                 = "${local.name_prefix}-cognito-post-confirmation"
  permissions_boundary = aws_iam_policy.workload_boundary.arn

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "lambda.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_role_policy" "cognito_post_confirmation" {
  name = "add-user-to-default-group"
  role = aws_iam_role.cognito_post_confirmation.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        # The pool id is random and the pool is recreated after a teardown, so any pool of the account.
        Sid      = "AddToGroup"
        Effect   = "Allow"
        Action   = "cognito-idp:AdminAddUserToGroup"
        Resource = "arn:aws:cognito-idp:${var.aws_region}:${local.account_id}:userpool/*"
      },
      {
        Sid      = "Logs"
        Effect   = "Allow"
        Action   = ["logs:CreateLogStream", "logs:PutLogEvents"]
        Resource = "arn:aws:logs:${var.aws_region}:${local.account_id}:log-group:/aws/lambda/${local.name_prefix}-cognito-post-confirmation:*"
      }
    ]
  })
}
