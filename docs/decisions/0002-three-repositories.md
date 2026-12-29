# 2. Three repositories

The spec showed one repo. The owner's standard is three: code, infrastructure and images. Each can change and be reviewed separately. The cost is that they must be checked out side by side, because the scripts here read local passwords from the infra repo. `POWEROPS_INFRA` overrides that path.
