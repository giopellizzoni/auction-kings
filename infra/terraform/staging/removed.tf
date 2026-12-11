# The IAM roles with their policies and the API certificate moved to infra/terraform/staging-bootstrap (ADR-014).
# These blocks drop them from this root's state WITHOUT destroying them in AWS, in case an older state still holds
# them. With a state that no longer has them, they do nothing; delete the file once every state has been through
# one apply of this configuration.

removed {
  from = aws_iam_role.github_actions_deploy
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_tf_state
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_networking
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_alb
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_tls
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_tls_certificate
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_deploy
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_rds
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_elasticache
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_sqs
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_secrets
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_logs
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_cognito
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_lambda
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.github_actions_iam
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_acm_certificate.api
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_acm_certificate_validation.api
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_route53_record.api_certificate_validation
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role.ecs_execution
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy_attachment.ecs_execution_managed
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.ecs_execution_secrets
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role.ecs_task
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.ecs_task_sqs
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role.cognito_post_confirmation
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_iam_role_policy.cognito_post_confirmation
  lifecycle {
    destroy = false
  }
}
