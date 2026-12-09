# ----- GitHub Actions deploy role -----
# The identity every staging workflow assumes through GitHub OIDC, with no long-lived credentials. It is defined
# here, not in the staging root, so that the role the deploy runs as cannot rewrite its own permissions
# (issue #240, ADR-014). Nothing in the staging root references it.

resource "aws_iam_role" "github_actions_deploy" {
  name = local.deploy_role_name

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Principal = {
        Federated = local.github_oidc_provider_arn
      }
      Action = "sts:AssumeRoleWithWebIdentity"
      Condition = {
        StringLike = {
          "token.actions.githubusercontent.com:sub" = var.github.repo
        }
        StringEquals = {
          "token.actions.githubusercontent.com:aud" = "sts.amazonaws.com"
        }
      }
    }]
  })

  # Deleting this role mid-run would invalidate the OIDC session a deploy is using. Destroying it is a
  # deliberate act: remove the lifecycle block, apply, then destroy.
  lifecycle {
    prevent_destroy = true
  }
}

# -- Terraform state backend (S3 + DynamoDB) --
# Reaches the staging state only: this root's state lives under another key of the same bucket.

resource "aws_iam_role_policy" "github_actions_tf_state" {
  name = "terraform-state"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid    = "TerraformStateBackend"
        Effect = "Allow"
        Action = [
          "s3:GetObject",
          "s3:PutObject",
          "s3:DeleteObject",
          "s3:ListBucket",
        ]
        Resource = [
          "arn:aws:s3:::auction-kings-terraform-state",
          "arn:aws:s3:::auction-kings-terraform-state/${var.environment}/*",
        ]
      },
      {
        Sid    = "TerraformStateLocking"
        Effect = "Allow"
        Action = [
          "dynamodb:GetItem",
          "dynamodb:PutItem",
          "dynamodb:DeleteItem",
          "dynamodb:DescribeTable",
        ]
        Resource = "arn:aws:dynamodb:${var.aws_region}:${local.account_id}:table/auction-kings-terraform-locks"
      }
    ]
  })
}

# -- Networking (VPC, subnets, SGs) --

resource "aws_iam_role_policy" "github_actions_networking" {
  name = "vpc-networking"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "VPCNetworking"
      Effect = "Allow"
      Action = [
        "ec2:CreateVpc", "ec2:DeleteVpc", "ec2:DescribeVpcs", "ec2:ModifyVpcAttribute", "ec2:DescribeVpcAttribute",
        "ec2:CreateSubnet", "ec2:DeleteSubnet", "ec2:DescribeSubnets",
        "ec2:CreateInternetGateway", "ec2:DeleteInternetGateway", "ec2:AttachInternetGateway", "ec2:DetachInternetGateway", "ec2:DescribeInternetGateways",
        # Staging has no NAT gateway (ADR-012). The NAT and Elastic IP actions stay so that a teardown can still
        # remove leftovers of an older setup.
        "ec2:AllocateAddress", "ec2:ReleaseAddress", "ec2:DescribeAddresses",
        "ec2:AssociateAddress", "ec2:DisassociateAddress",
        "ec2:CreateNatGateway", "ec2:DeleteNatGateway", "ec2:DescribeNatGateways",
        "ec2:CreateRouteTable", "ec2:DeleteRouteTable", "ec2:DescribeRouteTables",
        "ec2:CreateRoute", "ec2:DeleteRoute", "ec2:AssociateRouteTable", "ec2:DisassociateRouteTable",
        "ec2:CreateSecurityGroup", "ec2:DeleteSecurityGroup", "ec2:DescribeSecurityGroups", "ec2:DescribeSecurityGroupRules",
        "ec2:AuthorizeSecurityGroupIngress", "ec2:RevokeSecurityGroupIngress",
        "ec2:AuthorizeSecurityGroupEgress", "ec2:RevokeSecurityGroupEgress",
        "ec2:ModifySubnetAttribute",
        "ec2:DescribeAddressesAttribute",
        "ec2:DescribeAvailabilityZones", "ec2:DescribeNetworkInterfaces", "ec2:DescribeAccountAttributes",
        "ec2:CreateTags", "ec2:DeleteTags",
      ]
      Resource = "*"
    }]
  })
}

# -- ALB --

resource "aws_iam_role_policy" "github_actions_alb" {
  name = "load-balancer"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "LoadBalancer"
      Effect = "Allow"
      Action = [
        "elasticloadbalancing:CreateLoadBalancer", "elasticloadbalancing:DeleteLoadBalancer",
        "elasticloadbalancing:DescribeLoadBalancers", "elasticloadbalancing:DescribeLoadBalancerAttributes",
        "elasticloadbalancing:ModifyLoadBalancerAttributes", "elasticloadbalancing:SetSecurityGroups",
        "elasticloadbalancing:CreateTargetGroup", "elasticloadbalancing:DeleteTargetGroup",
        "elasticloadbalancing:DescribeTargetGroups", "elasticloadbalancing:DescribeTargetGroupAttributes",
        "elasticloadbalancing:ModifyTargetGroupAttributes", "elasticloadbalancing:DescribeTargetHealth",
        "elasticloadbalancing:CreateListener", "elasticloadbalancing:DeleteListener",
        "elasticloadbalancing:DescribeListeners", "elasticloadbalancing:DescribeListenerAttributes",
        "elasticloadbalancing:ModifyListener",
        "elasticloadbalancing:AddTags", "elasticloadbalancing:RemoveTags", "elasticloadbalancing:DescribeTags",
      ]
      Resource = "*"
    }]
  })
}

# -- DNS record and certificate lookup of the API (Route 53, ACM, listener certificates) --
# The deploy role reads the certificate this root issued; it cannot request, tag or delete one.
#
# A customer-managed policy, not an inline one: the inline policies of a role share a 10,240-character quota
# (issue #241) and this is the part that did not exist before, so it does not need a policy already in AWS to move.
# It still cannot be changed by the deploy role: it has no IAM permission on policies, and it cannot attach or
# detach anything on itself.

resource "aws_iam_policy" "deploy_dns" {
  name        = local.deploy_dns_policy_name
  description = "Route 53 record, certificate lookup and listener certificates for the ${var.environment} deploy role."

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        # The data source in the staging root finds the certificate by its domain name. ListCertificates does not
        # support resource-level permissions.
        Sid      = "CertificateList"
        Effect   = "Allow"
        Action   = "acm:ListCertificates"
        Resource = "*"
      },
      {
        Sid      = "CertificateRead"
        Effect   = "Allow"
        Action   = ["acm:DescribeCertificate", "acm:ListTagsForCertificate"]
        Resource = "arn:aws:acm:${var.aws_region}:${local.account_id}:certificate/*"
      },
      {
        Sid      = "DnsList"
        Effect   = "Allow"
        Action   = ["route53:ListHostedZones", "route53:ListHostedZonesByName"]
        Resource = "*"
      },
      {
        # Records can be written in this zone only. The id comes from a variable so that this policy depends on
        # nothing that needs the permissions it grants.
        Sid    = "DnsZone"
        Effect = "Allow"
        Action = [
          "route53:GetHostedZone", "route53:ListResourceRecordSets", "route53:ListTagsForResource",
          "route53:ChangeResourceRecordSets",
        ]
        Resource = "arn:aws:route53:::hostedzone/${var.dns.zone_id}"
      },
      {
        Sid      = "DnsChangeStatus"
        Effect   = "Allow"
        Action   = "route53:GetChange"
        Resource = "arn:aws:route53:::change/*"
      },
      {
        Sid    = "ListenerCertificates"
        Effect = "Allow"
        Action = [
          "elasticloadbalancing:DescribeListenerCertificates",
          "elasticloadbalancing:AddListenerCertificates", "elasticloadbalancing:RemoveListenerCertificates",
        ]
        Resource = "*"
      }
    ]
  })
}

resource "aws_iam_role_policy_attachment" "github_actions_deploy_dns" {
  role       = aws_iam_role.github_actions_deploy.name
  policy_arn = aws_iam_policy.deploy_dns.arn
}

# -- ECS (deploy + Terraform provisioning) --

resource "aws_iam_role_policy" "github_actions_deploy" {
  name = "ecs-deploy"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "ECS"
      Effect = "Allow"
      Action = [
        "ecs:CreateCluster", "ecs:DeleteCluster", "ecs:DescribeClusters",
        "ecs:PutClusterCapacityProviders",
        "ecs:CreateService", "ecs:DeleteService", "ecs:DescribeServices", "ecs:UpdateService",
        "ecs:RegisterTaskDefinition", "ecs:DeregisterTaskDefinition",
        "ecs:DescribeTaskDefinition", "ecs:ListTaskDefinitions",
        "ecs:ListTasks", "ecs:DescribeTasks",
        "ecs:TagResource", "ecs:UntagResource", "ecs:ListTagsForResource",
      ]
      Resource = "*"
    }]
  })
}

# -- RDS --

resource "aws_iam_role_policy" "github_actions_rds" {
  name = "rds"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "RDS"
      Effect = "Allow"
      Action = [
        "rds:CreateDBInstance", "rds:DeleteDBInstance", "rds:DescribeDBInstances", "rds:ModifyDBInstance",
        "rds:CreateDBSubnetGroup", "rds:DeleteDBSubnetGroup", "rds:DescribeDBSubnetGroups",
        "rds:AddTagsToResource", "rds:RemoveTagsFromResource", "rds:ListTagsForResource",
      ]
      Resource = "*"
    }]
  })
}

# -- ElastiCache --

resource "aws_iam_role_policy" "github_actions_elasticache" {
  name = "elasticache"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "ElastiCache"
      Effect = "Allow"
      Action = [
        "elasticache:CreateReplicationGroup", "elasticache:DeleteReplicationGroup",
        "elasticache:DescribeReplicationGroups", "elasticache:ModifyReplicationGroup",
        "elasticache:CreateCacheSubnetGroup", "elasticache:DeleteCacheSubnetGroup",
        "elasticache:DescribeCacheSubnetGroups", "elasticache:DescribeCacheClusters",
        "elasticache:AddTagsToResource", "elasticache:RemoveTagsFromResource", "elasticache:ListTagsForResource",
      ]
      Resource = "*"
    }]
  })
}

# -- SQS --

resource "aws_iam_role_policy" "github_actions_sqs" {
  name = "sqs"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "SQS"
      Effect = "Allow"
      Action = [
        "sqs:CreateQueue", "sqs:DeleteQueue",
        "sqs:GetQueueAttributes", "sqs:SetQueueAttributes", "sqs:GetQueueUrl",
        "sqs:TagQueue", "sqs:UntagQueue", "sqs:ListQueueTags",
      ]
      Resource = "arn:aws:sqs:${var.aws_region}:${local.account_id}:${local.name_prefix}-*"
    }]
  })
}

# -- Secrets Manager --

resource "aws_iam_role_policy" "github_actions_secrets" {
  name = "secrets-manager"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "SecretsManager"
      Effect = "Allow"
      Action = [
        "secretsmanager:CreateSecret", "secretsmanager:DeleteSecret",
        "secretsmanager:DescribeSecret", "secretsmanager:GetSecretValue",
        "secretsmanager:PutSecretValue", "secretsmanager:UpdateSecret",
        "secretsmanager:TagResource", "secretsmanager:UntagResource",
        "secretsmanager:GetResourcePolicy", "secretsmanager:PutResourcePolicy", "secretsmanager:DeleteResourcePolicy",
      ]
      Resource = "arn:aws:secretsmanager:${var.aws_region}:${local.account_id}:secret:/auction-kings/${var.environment}/*"
    }]
  })
}

# -- CloudWatch Logs --

resource "aws_iam_role_policy" "github_actions_logs" {
  name = "cloudwatch-logs"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid    = "CloudWatchLogsManage"
        Effect = "Allow"
        Action = [
          "logs:CreateLogGroup", "logs:DeleteLogGroup",
          "logs:PutRetentionPolicy", "logs:DeleteRetentionPolicy",
          "logs:TagLogGroup", "logs:UntagLogGroup", "logs:ListTagsLogGroup",
          "logs:TagResource", "logs:UntagResource", "logs:ListTagsForResource",
        ]
        Resource = [
          "arn:aws:logs:${var.aws_region}:${local.account_id}:log-group:/ecs/${local.name_prefix}-*",
          "arn:aws:logs:${var.aws_region}:${local.account_id}:log-group:/aws/lambda/${local.name_prefix}-*",
        ]
      },
      {
        # DescribeLogGroups is a list-level action; AWS evaluates it against
        # arn:...:log-group::log-stream: (empty name), so it requires Resource = "*".
        Sid      = "CloudWatchLogsDescribe"
        Effect   = "Allow"
        Action   = ["logs:DescribeLogGroups"]
        Resource = "*"
      }
    ]
  })
}

# -- Cognito (user pool, app client, groups) --

resource "aws_iam_role_policy" "github_actions_cognito" {
  name = "cognito"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        # A pool has no ARN until it exists, so creating one cannot be scoped to a resource.
        Sid      = "CognitoCreatePool"
        Effect   = "Allow"
        Action   = ["cognito-idp:CreateUserPool", "cognito-idp:ListUserPools"]
        Resource = "*"
      },
      {
        Sid    = "CognitoManagePool"
        Effect = "Allow"
        Action = [
          "cognito-idp:DescribeUserPool", "cognito-idp:UpdateUserPool", "cognito-idp:DeleteUserPool",
          "cognito-idp:GetUserPoolMfaConfig", "cognito-idp:SetUserPoolMfaConfig",
          "cognito-idp:CreateUserPoolClient", "cognito-idp:DescribeUserPoolClient",
          "cognito-idp:UpdateUserPoolClient", "cognito-idp:DeleteUserPoolClient",
          "cognito-idp:CreateGroup", "cognito-idp:GetGroup", "cognito-idp:UpdateGroup", "cognito-idp:DeleteGroup",
          "cognito-idp:TagResource", "cognito-idp:UntagResource", "cognito-idp:ListTagsForResource",
        ]
        Resource = "arn:aws:cognito-idp:${var.aws_region}:${local.account_id}:userpool/*"
      }
    ]
  })
}

# -- Lambda (Cognito post-confirmation trigger) --

resource "aws_iam_role_policy" "github_actions_lambda" {
  name = "lambda"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid    = "LambdaFunctions"
      Effect = "Allow"
      Action = [
        "lambda:CreateFunction", "lambda:DeleteFunction",
        "lambda:GetFunction", "lambda:GetFunctionConfiguration", "lambda:GetFunctionCodeSigningConfig",
        "lambda:GetRuntimeManagementConfig", "lambda:ListVersionsByFunction",
        "lambda:UpdateFunctionCode", "lambda:UpdateFunctionConfiguration",
        "lambda:AddPermission", "lambda:RemovePermission", "lambda:GetPolicy",
        "lambda:TagResource", "lambda:UntagResource", "lambda:ListTags",
      ]
      Resource = "arn:aws:lambda:${var.aws_region}:${local.account_id}:function:${local.name_prefix}-*"
    }]
  })
}

# -- IAM: the workload roles, and nothing that can raise the deploy role itself --
#
# Three layers keep the deploy role from escalating (issue #240):
#   1. It can create roles and attach policies only when the role carries the workload boundary, which caps what
#      any such role can ever do (iam.workload-boundary.tf).
#   2. It can pass a role to a service only for the three workload roles.
#   3. Explicit denies, which beat every allow: no IAM write on itself, no change to the boundary or to its own
#      managed policy, and the boundary can never be removed from a role.

resource "aws_iam_role_policy" "github_actions_iam" {
  name = "iam-roles"
  role = aws_iam_role.github_actions_deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid    = "WorkloadRolesRead"
        Effect = "Allow"
        Action = [
          "iam:GetRole", "iam:ListRoleTags",
          "iam:GetRolePolicy", "iam:ListRolePolicies", "iam:ListAttachedRolePolicies",
          "iam:ListInstanceProfilesForRole",
        ]
        Resource = "${local.role_arn_prefix}-*"
      },
      {
        # No UpdateAssumeRolePolicy: the trust policy is written when the role is created and only an admin can change
        # it later, so the deploy cannot open a role to another principal. TagRole stays because CreateRole with tags
        # (the provider default_tags) needs it; UntagRole does not, and no policy of the account reads tags.
        Sid      = "WorkloadRolesManage"
        Effect   = "Allow"
        Action   = ["iam:DeleteRole", "iam:UpdateRole", "iam:TagRole"]
        Resource = "${local.role_arn_prefix}-*"
      },
      {
        # iam:PermissionsBoundary is the boundary on the request (CreateRole, PutRolePermissionsBoundary) or the one
        # already on the target role (the policy actions). A role without it cannot be created or changed here.
        Sid    = "WorkloadRolesWithBoundary"
        Effect = "Allow"
        Action = [
          "iam:CreateRole", "iam:PutRolePermissionsBoundary",
          "iam:PutRolePolicy", "iam:DeleteRolePolicy", "iam:DetachRolePolicy",
        ]
        Resource = "${local.role_arn_prefix}-*"
        Condition = {
          StringEquals = { "iam:PermissionsBoundary" = local.workload_boundary_arn }
        }
      },
      {
        Sid      = "WorkloadRolesAttachManaged"
        Effect   = "Allow"
        Action   = "iam:AttachRolePolicy"
        Resource = "${local.role_arn_prefix}-*"
        Condition = {
          StringEquals = {
            "iam:PermissionsBoundary" = local.workload_boundary_arn
            "iam:PolicyARN"           = ["arn:aws:iam::aws:policy/service-role/AmazonECSTaskExecutionRolePolicy"]
          }
        }
      },
      {
        # No role can be passed to a service apart from these three, so a role the deploy creates by itself is
        # never usable by ECS or Lambda.
        Sid      = "PassWorkloadRoles"
        Effect   = "Allow"
        Action   = "iam:PassRole"
        Resource = local.workload_role_arns
        Condition = {
          StringEquals = { "iam:PassedToService" = ["ecs-tasks.amazonaws.com", "lambda.amazonaws.com"] }
        }
      },
      {
        Sid      = "ServiceLinkedRoles"
        Effect   = "Allow"
        Action   = "iam:CreateServiceLinkedRole"
        Resource = "arn:aws:iam::${local.account_id}:role/aws-service-role/*"
        Condition = {
          StringLike = {
            "iam:AWSServiceName" = [
              "ecs.amazonaws.com",
              "elasticache.amazonaws.com"
            ]
          }
        }
      },
      {
        # Wildcards on purpose: whatever IAM adds later under these verbs stays denied on this role.
        Sid    = "DenyChangingItself"
        Effect = "Deny"
        Action = [
          "iam:Put*", "iam:Attach*", "iam:Detach*", "iam:Delete*",
          "iam:Update*", "iam:Tag*", "iam:Untag*",
        ]
        Resource = local.deploy_role_arn
      },
      {
        Sid    = "DenyChangingItsPolicies"
        Effect = "Deny"
        Action = [
          "iam:CreatePolicyVersion", "iam:SetDefaultPolicyVersion", "iam:DeletePolicyVersion", "iam:DeletePolicy",
        ]
        Resource = [local.workload_boundary_arn, local.deploy_dns_policy_arn]
      },
      {
        Sid      = "DenyRemovingAnyBoundary"
        Effect   = "Deny"
        Action   = "iam:DeleteRolePermissionsBoundary"
        Resource = "*"
      }
    ]
  })
}
