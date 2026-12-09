resource "aws_ecs_task_definition" "worker" {
  family                   = "${local.name_prefix}-worker"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = var.ecs.worker_cpu
  memory                   = var.ecs.worker_memory
  execution_role_arn       = aws_iam_role.ecs_execution.arn
  task_role_arn            = aws_iam_role.ecs_task.arn

  container_definitions = jsonencode([
    {
      name      = "worker"
      image     = var.ecs.worker_image
      essential = true

      environment = [
        { name = "ASPNETCORE_ENVIRONMENT", value = "Production" },
        { name = "ConnectionStrings__DefaultConnection", value = local.db_connection_string },
        { name = "ConnectionStrings__Redis", value = local.redis_connection_string },
        { name = "AWS__SQS__BidQueueUrl", value = aws_sqs_queue.bid_events.url },
        { name = "AWS_DEFAULT_REGION", value = var.aws_region },
      ]

      # Injected at task start by the execution role. Created empty by Terraform; the value is set out of
      # band (docs/runbook.md section 7). The task fails to start until the secret has a value.
      secrets = [
        { name = "MediatR__License", valueFrom = aws_secretsmanager_secret.mediatr_license.arn },
      ]

      logConfiguration = {
        logDriver = "awslogs"
        options = {
          "awslogs-group"         = aws_cloudwatch_log_group.worker.name
          "awslogs-region"        = var.aws_region
          "awslogs-stream-prefix" = "worker"
        }
      }
    }
  ])

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-worker-task"
  })
}

resource "aws_ecs_service" "worker" {
  name            = "${local.name_prefix}-worker"
  cluster         = aws_ecs_cluster.main.id
  task_definition = aws_ecs_task_definition.worker.arn
  desired_count   = var.ecs.worker_desired_count

  # Spot, like the API (ADR-015).
  capacity_provider_strategy {
    capacity_provider = "FARGATE_SPOT"
    weight            = 1
  }

  # Public subnets with a public IP for outbound traffic through the Internet Gateway (no NAT Gateway, ADR-012).
  # The security group has no ingress rule, so nothing can connect to the task.
  network_configuration {
    subnets          = aws_subnet.public[*].id
    security_groups  = [aws_security_group.worker.id]
    assign_public_ip = true
  }

  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }

  deployment_controller {
    type = "ECS"
  }

  lifecycle {
    ignore_changes = [task_definition]
  }

  depends_on = [aws_ecs_cluster_capacity_providers.fargate]

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-worker-service"
  })
}
