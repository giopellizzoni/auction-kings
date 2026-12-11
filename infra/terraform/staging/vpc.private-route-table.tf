# The private subnets hold only RDS and ElastiCache and have no way out to the internet: the table keeps just the
# VPC's implicit local route. Anything that needs outbound access belongs in a public subnet (ADR-012).
resource "aws_route_table" "private" {
  vpc_id = aws_vpc.this.id

  # An explicit empty list: omitting the argument would leave routes that already exist in place.
  route = []

  tags = merge(local.common_tags, {
    Name = "${local.name_prefix}-private-rt"
  })
}

resource "aws_route_table_association" "private" {
  count = 2

  subnet_id      = aws_subnet.private[count.index].id
  route_table_id = aws_route_table.private.id
}
