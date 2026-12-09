# ----- Permissions boundary of the workload roles -----
# A boundary is a ceiling: a role that carries it can do only what both its own policies and this one allow. The
# deploy role may create roles and write their policies only with this boundary attached (iam.deploy-role.tf), so
# whatever it puts in such a role, the role still cannot reach IAM, STS, Organizations or anything outside this list.
#
# The list is the union of what the three workload roles of the staging root need today:
#   ecs-execution            AmazonECSTaskExecutionRolePolicy (ECR pull, log writes) + read of the staging secrets
#   ecs-task                 the bid-events queues
#   cognito-post-confirmation  add a user to a group of the pool, write its own logs
# A new permission for a workload role is added here first (apply this root), then to the role in the staging root.

resource "aws_iam_policy" "workload_boundary" {
  name        = local.workload_boundary_name
  description = "Ceiling for the ${var.environment} workload roles. Not granted to anything by itself."

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "ReadStagingSecrets"
        Effect   = "Allow"
        Action   = "secretsmanager:GetSecretValue"
        Resource = "arn:aws:secretsmanager:${var.aws_region}:${local.account_id}:secret:/auction-kings/${var.environment}/*"
      },
      {
        Sid    = "BidEventQueues"
        Effect = "Allow"
        Action = [
          "sqs:SendMessage", "sqs:ReceiveMessage", "sqs:DeleteMessage",
          "sqs:GetQueueAttributes", "sqs:GetQueueUrl",
        ]
        Resource = "arn:aws:sqs:${var.aws_region}:${local.account_id}:${local.name_prefix}-*"
      },
      {
        # '*' also matches the ':log-stream:...' part of a stream ARN.
        Sid    = "WriteLogs"
        Effect = "Allow"
        Action = ["logs:CreateLogStream", "logs:PutLogEvents"]
        Resource = [
          "arn:aws:logs:${var.aws_region}:${local.account_id}:log-group:/ecs/${local.name_prefix}-*",
          "arn:aws:logs:${var.aws_region}:${local.account_id}:log-group:/aws/lambda/${local.name_prefix}-*",
        ]
      },
      {
        Sid    = "PullImages"
        Effect = "Allow"
        Action = [
          "ecr:BatchCheckLayerAvailability", "ecr:GetDownloadUrlForLayer", "ecr:BatchGetImage",
        ]
        Resource = "arn:aws:ecr:${var.aws_region}:${local.account_id}:repository/*"
      },
      {
        # Does not support resource-level permissions.
        Sid      = "EcrLogin"
        Effect   = "Allow"
        Action   = "ecr:GetAuthorizationToken"
        Resource = "*"
      },
      {
        Sid      = "AddUserToGroup"
        Effect   = "Allow"
        Action   = "cognito-idp:AdminAddUserToGroup"
        Resource = "arn:aws:cognito-idp:${var.aws_region}:${local.account_id}:userpool/*"
      },
    ]
  })
}
