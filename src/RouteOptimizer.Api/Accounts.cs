using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RouteOptimizer.Persistence;

[DbContext(typeof(RoutingDb))]
[Migration("20261213000200_Accounts")]
public sealed class Accounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE employees (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                company_id bigint NOT NULL REFERENCES companies ON DELETE CASCADE,
                email text UNIQUE NOT NULL,
                full_name text NOT NULL,
                phone text NOT NULL DEFAULT '',
                role text NOT NULL CHECK (role IN ('Admin','Dispatcher','Driver')),
                active boolean NOT NULL DEFAULT true,
                password_hash text NOT NULL,
                version bigint NOT NULL DEFAULT 1
            );
            CREATE TABLE sessions (
                token_hash text PRIMARY KEY,
                employee_id bigint NOT NULL REFERENCES employees ON DELETE CASCADE,
                expires_at timestamptz NOT NULL DEFAULT now() + interval '12 hours'
            );
            CREATE TABLE audit_events (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                company_id bigint NOT NULL REFERENCES companies ON DELETE CASCADE,
                actor_id bigint REFERENCES employees ON DELETE SET NULL,
                event_time timestamptz NOT NULL DEFAULT now(),
                action text NOT NULL,
                entity text NOT NULL,
                entity_id bigint NOT NULL,
                outcome text NOT NULL,
                request_id text NOT NULL
            );
            """);
    }
}
