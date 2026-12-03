# Two EC2 instances (IaaS, the base task): the edge (nginx, proxy, MCP server) and the
# warehouse (three nodes). Configured at boot by cloud-init (user-data.sh.tftpl): Docker,
# the compose plugin, swap, and the instance settings the deploy script reads. The
# application itself arrives later, from CD, through SSM Run Command.

data "aws_ssm_parameter" "al2023" {
  name = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-x86_64"
}

locals {
  registry = "${data.aws_caller_identity.current.account_id}.dkr.ecr.${var.region}.amazonaws.com"
  common_settings = {
    project      = var.project
    region       = var.region
    registry     = local.registry
    log_group    = aws_cloudwatch_log_group.app.name
    param_prefix = "/${var.project}"
  }
}

resource "aws_instance" "warehouse" {
  ami                    = data.aws_ssm_parameter.al2023.value
  instance_type          = var.instance_type
  subnet_id              = aws_subnet.public[0].id
  vpc_security_group_ids = [aws_security_group.warehouse.id]
  iam_instance_profile   = aws_iam_instance_profile.instance.name

  user_data = templatefile("${path.module}/user-data.sh.tftpl", merge(local.common_settings, {
    role           = "warehouse"
    warehouse_host = ""
    redis_endpoint = ""
  }))
  user_data_replace_on_change = true

  # IMDSv2 only; hop limit 2 so the containers (one bridge hop away) get the role.
  metadata_options {
    http_tokens                 = "required"
    http_put_response_hop_limit = 2
  }

  root_block_device {
    volume_size = 20
    volume_type = "gp3"
  }

  tags = { Name = "${var.project}-warehouse", Role = "warehouse" }
}

resource "aws_instance" "edge" {
  ami                    = data.aws_ssm_parameter.al2023.value
  instance_type          = var.instance_type
  subnet_id              = aws_subnet.public[0].id
  vpc_security_group_ids = [aws_security_group.edge.id]
  iam_instance_profile   = aws_iam_instance_profile.instance.name

  user_data = templatefile("${path.module}/user-data.sh.tftpl", merge(local.common_settings, {
    role           = "edge"
    warehouse_host = aws_instance.warehouse.private_ip
    redis_endpoint = "${aws_elasticache_cluster.main.cache_nodes[0].address}:6379"
  }))
  user_data_replace_on_change = true

  metadata_options {
    http_tokens                 = "required"
    http_put_response_hop_limit = 2
  }

  root_block_device {
    volume_size = 20
    volume_type = "gp3"
  }

  tags = { Name = "${var.project}-edge", Role = "edge" }
}

# A fixed public address for the edge, so the API Gateway integration survives a
# stop/start of the instance.
resource "aws_eip" "edge" {
  instance = aws_instance.edge.id
  domain   = "vpc"
  tags     = { Name = "${var.project}-edge" }
}
