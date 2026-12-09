locals {
  name_prefix = "auction-kings-${var.environment}"

  # common_tags is intentionally minimal: Project, Environment, and ManagedBy
  # are already applied globally via the provider's default_tags in main.tf.
  # Add resource-specific tags with merge(local.common_tags, { Name = "..." }).
  common_tags = {}

  azs           = slice(data.aws_availability_zones.available.names, 0, 2)
  public_cidrs  = var.vpc.public_subnets
  private_cidrs = var.vpc.private_subnets

  # The workload roles belong to infra/terraform/staging-bootstrap; their ARNs are built from the names they are given
  # there, so this root needs no remote state of that one.
  role_arn_prefix                    = "arn:aws:iam::${data.aws_caller_identity.current.account_id}:role/${local.name_prefix}"
  ecs_execution_role_arn             = "${local.role_arn_prefix}-ecs-execution"
  ecs_task_role_arn                  = "${local.role_arn_prefix}-ecs-task"
  cognito_post_confirmation_role_arn = "${local.role_arn_prefix}-cognito-post-confirmation"

  # Build the PostgreSQL connection string from RDS outputs.
  db_connection_string = "Host=${aws_db_instance.postgres.address};Port=${aws_db_instance.postgres.port};Database=${var.rds.name};Username=${var.rds.username};Password=${random_password.db.result};SSL Mode=Require;Trust Server Certificate=true"

  # Redis connection string — TLS required by ElastiCache AUTH token.
  redis_connection_string = "${aws_elasticache_replication_group.redis.primary_endpoint_address}:6379,password=${random_password.redis.result},ssl=true,abortConnect=false"

  # Cognito post-confirmation trigger. The group every new account joins is a literal shared by the group
  # resource and the function: the pool references the function, so the function cannot reference the group.
  post_confirmation_function_name = "${local.name_prefix}-cognito-post-confirmation"
  default_user_group              = "Bidder"
}
