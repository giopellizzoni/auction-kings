locals {
  name_prefix = "auction-kings-${var.environment}"

  # common_tags is intentionally minimal: Project, Environment, and ManagedBy
  # are already applied globally via the provider's default_tags in main.tf.
  # Add resource-specific tags with merge(local.common_tags, { Name = "..." }).
  common_tags = {}

  azs           = slice(data.aws_availability_zones.available.names, 0, 2)
  public_cidrs  = var.vpc.public_subnets
  private_cidrs = var.vpc.private_subnets

  # Permissions boundary of every role this configuration creates. The policy belongs to infra/terraform/staging-bootstrap;
  # its ARN is built from the name it is given there, so this root needs no remote state of that one.
  workload_boundary_arn = "arn:aws:iam::${data.aws_caller_identity.current.account_id}:policy/${local.name_prefix}-workload-boundary"

  # Build the PostgreSQL connection string from RDS outputs.
  db_connection_string = "Host=${aws_db_instance.postgres.address};Port=${aws_db_instance.postgres.port};Database=${var.rds.name};Username=${var.rds.username};Password=${random_password.db.result};SSL Mode=Require;Trust Server Certificate=true"

  # Redis connection string — TLS required by ElastiCache AUTH token.
  redis_connection_string = "${aws_elasticache_replication_group.redis.primary_endpoint_address}:6379,password=${random_password.redis.result},ssl=true,abortConnect=false"

  # Cognito post-confirmation trigger. The group every new account joins is a literal shared by the group
  # resource and the function: the pool references the function, so the function cannot reference the group.
  post_confirmation_function_name = "${local.name_prefix}-cognito-post-confirmation"
  default_user_group              = "Bidder"
}
