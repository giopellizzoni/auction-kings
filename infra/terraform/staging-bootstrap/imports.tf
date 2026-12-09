# The deploy role and its inline policies were created before this root existed (by the staging root, then kept
# out of its state by the teardown workflow). They are imported on the first plan; once the state holds them,
# these blocks do nothing and can stay.
#
# The old tls-dns and tls-certificate-delete inline policies are not listed. The first never reached AWS and the
# second is not defined any more. The DNS and certificate-lookup permissions are now a managed policy.

import {
  to = aws_iam_role.github_actions_deploy
  id = "auction-kings-staging-github-deploy"
}

import {
  to = aws_iam_role_policy.github_actions_tf_state
  id = "auction-kings-staging-github-deploy:terraform-state"
}

import {
  to = aws_iam_role_policy.github_actions_networking
  id = "auction-kings-staging-github-deploy:vpc-networking"
}

import {
  to = aws_iam_role_policy.github_actions_alb
  id = "auction-kings-staging-github-deploy:load-balancer"
}

import {
  to = aws_iam_role_policy.github_actions_deploy
  id = "auction-kings-staging-github-deploy:ecs-deploy"
}

import {
  to = aws_iam_role_policy.github_actions_rds
  id = "auction-kings-staging-github-deploy:rds"
}

import {
  to = aws_iam_role_policy.github_actions_elasticache
  id = "auction-kings-staging-github-deploy:elasticache"
}

import {
  to = aws_iam_role_policy.github_actions_sqs
  id = "auction-kings-staging-github-deploy:sqs"
}

import {
  to = aws_iam_role_policy.github_actions_secrets
  id = "auction-kings-staging-github-deploy:secrets-manager"
}

import {
  to = aws_iam_role_policy.github_actions_logs
  id = "auction-kings-staging-github-deploy:cloudwatch-logs"
}

import {
  to = aws_iam_role_policy.github_actions_cognito
  id = "auction-kings-staging-github-deploy:cognito"
}

import {
  to = aws_iam_role_policy.github_actions_lambda
  id = "auction-kings-staging-github-deploy:lambda"
}

import {
  to = aws_iam_role_policy.github_actions_iam
  id = "auction-kings-staging-github-deploy:iam-roles"
}
