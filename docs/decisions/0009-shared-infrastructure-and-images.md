# 9. Shared infrastructure and images repositories

Replaces the layout in decision 2. The code keeps its own repository. Infrastructure and images moved into one shared repository each, with a folder for every project.

A fix to a base image or a security setting is now made and reviewed in one place. The cost is that a change there can affect several projects, so each project keeps its own folder and, for Terraform, its own state and its own cloud role.
