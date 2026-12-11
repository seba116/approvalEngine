# Automated tests

Run from the repository root: dotnet test tests/Approval.Tests.csproj

Tests exercise the engine, HTTP API with isolated temporary SQLite databases, and relational uniqueness. No production database is required. These tests are authored but not yet executed in the assistant environment.