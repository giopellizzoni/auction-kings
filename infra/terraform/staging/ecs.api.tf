resource "aws_ecs_cluster" "main" {
  name = local.name_prefix

  setting {
    name  = "containerInsights"
    value = "enabled"
  }

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-cluster"
  })
}

resource "aws_ecs_cluster_capacity_providers" "fargate" {
  cluster_name       = aws_ecs_cluster.main.name
  capacity_providers = ["FARGATE", "FARGATE_SPOT"]

  # Staging runs on Spot (ADR-015). To go back to regular Fargate, use "FARGATE" here and in both services.
  default_capacity_provider_strategy {
    weight            = 1
    capacity_provider = "FARGATE_SPOT"
  }
}

resource "aws_ecs_task_definition" "api" {
  family                   = "${local.name_prefix}-api"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = var.ecs.api_cpu
  memory                   = var.ecs.api_memory
  execution_role_arn       = aws_iam_role.ecs_execution.arn
  task_role_arn            = aws_iam_role.ecs_task.arn

  container_definitions = jsonencode([
    {
      name      = "api"
      image     = var.ecs.api_image
      essential = true

      portMappings = [
        { containerPort = 8080, protocol = "tcp" }
      ]

      environment = [
        { name = "ASPNETCORE_ENVIRONMENT", value = "Staging" },
        { name = "ASPNETCORE_URLS", value = "http://+:8080" },
        # Apply pending EF Core migrations on startup (EF takes a DB lock, so concurrent tasks are safe).
        { name = "Database__MigrateOnStartup", value = "true" },
        { name = "ConnectionStrings__DefaultConnection", value = local.db_connection_string },
        { name = "ConnectionStrings__Redis", value = local.redis_connection_string },
        # Cognito is the only identity provider. There is deliberately no Jwt__* setting: the local HS256 scheme
        # (Jwt:Enabled) is Development-only, so no shared signing secret exists here to read and sign Admin tokens
        # with (ADR-006), and /dev/token is not enabled either (ADR-013).
        { name = "Cognito__Region", value = var.aws_region },
        { name = "Cognito__UserPoolId", value = aws_cognito_user_pool.users.id },
        { name = "Cognito__ClientIds__0", value = aws_cognito_user_pool_client.api.id },
        { name = "AWS__SQS__BidQueueUrl", value = aws_sqs_queue.bid_events.url },
        { name = "AWS_DEFAULT_REGION", value = var.aws_region },
      ]

      # Secrets injected at task start by the execution role — never appear in plain-text env vars in the console.
      secrets = [
        # Created empty by Terraform; the value is set out of band (docs/runbook.md section 7).
        # The task fails to start until the secret has a value.
        { name = "MediatR__License", valueFrom = aws_secretsmanager_secret.mediatr_license.arn },
      ]

      logConfiguration = {
        logDriver = "awslogs"
        options = {
          "awslogs-group"         = aws_cloudwatch_log_group.api.name
          "awslogs-region"        = var.aws_region
          "awslogs-stream-prefix" = "api"
        }
      }

      healthCheck = {
        command     = ["CMD-SHELL", "curl -sf http://localhost:8080/health/live || exit 1"]
        interval    = 30
        timeout     = 10
        retries     = 3
        startPeriod = 120 # migrations run inside startup (Database__MigrateOnStartup)
      }
    }
  ])

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-api-task"
  })
}

resource "aws_ecs_service" "api" {
  name            = "${local.name_prefix}-api"
  cluster         = aws_ecs_cluster.main.id
  task_definition = aws_ecs_task_definition.api.arn
  desired_count   = var.ecs.api_desired_count

  # Spot: AWS can stop a task with a 2-minute warning and ECS starts another one (ADR-015). The task definition still
  # requires FARGATE; only the capacity provider changes.
  capacity_provider_strategy {
    capacity_provider = "FARGATE_SPOT"
    weight            = 1
  }

  # Public subnets with a public IP for outbound traffic through the Internet Gateway (no NAT Gateway, ADR-012).
  # Inbound stays closed by the security group: only the ALB reaches port 8080.
  network_configuration {
    subnets          = aws_subnet.public[*].id
    security_groups  = [aws_security_group.api.id]
    assign_public_ip = true
  }

  load_balancer {
    target_group_arn = aws_lb_target_group.api.arn
    container_name   = "api"
    container_port   = 8080
  }

  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }

  deployment_controller {
    type = "ECS"
  }

  # Allow Terraform to update the task definition without destroying the service.
  lifecycle {
    ignore_changes = [task_definition]
  }

  # The target group must be attached to the load balancer before the service registers in it.
  depends_on = [aws_lb_listener.https, aws_ecs_cluster_capacity_providers.fargate]

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-api-service"
  })
}
