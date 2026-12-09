# Every role below carries the workload boundary from the bootstrap root: the deploy role is allowed to create
# roles and write their policies only with it, and the boundary caps what they can ever do (ADR-014). A permission a
# role needs that the boundary lacks is added there first.

# ----- ECS Task Execution Role -----
# Used by the ECS agent to pull images and push logs.

resource "aws_iam_role" "ecs_execution" {
  name                 = "${local.name_prefix}-ecs-execution"
  permissions_boundary = local.workload_boundary_arn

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

# Allow the execution role to read secrets so ECS can inject them as env vars.
resource "aws_iam_role_policy" "ecs_execution_secrets" {
  name = "read-${var.environment}-secrets"
  role = aws_iam_role.ecs_execution.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Action = ["secretsmanager:GetSecretValue"]
      Resource = [
        aws_secretsmanager_secret.db_password.arn,
        aws_secretsmanager_secret.redis_auth.arn,
        aws_secretsmanager_secret.mediatr_license.arn,
      ]
    }]
  })
}

# ----- ECS Task Role -----
# Assumed by the running application container for runtime AWS API calls.

resource "aws_iam_role" "ecs_task" {
  name                 = "${local.name_prefix}-ecs-task"
  permissions_boundary = local.workload_boundary_arn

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
        aws_sqs_queue.bid_events.arn,
        aws_sqs_queue.bid_events_dlq.arn,
      ]
    }]
  })
}

# The GitHub Actions deploy role and its policies are not defined here: they live in infra/terraform/staging-bootstrap,
# applied by hand with administrator credentials (ADR-014), so the role this configuration runs as cannot rewrite
# its own permissions.

data "aws_caller_identity" "current" {}
