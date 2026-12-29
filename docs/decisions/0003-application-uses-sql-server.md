# 3. The application layer uses EF Core's SQL Server provider directly

Use cases query through `IPowerOpsDb`, which exposes `DbSet`s, and use SQL Server functions such as `DATEDIFF`. A repository layer that hid EF Core would add code without a second database to justify it. The cost is that use cases are tested against a real SQL Server and not in memory, which is where the locking and index rules live anyway.
