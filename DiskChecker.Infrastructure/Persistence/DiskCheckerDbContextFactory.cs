using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DiskChecker.Infrastructure.Persistence;

/// <summary>Design-time factory used only by EF Core migration tooling.</summary>
public sealed class DiskCheckerDbContextFactory : IDesignTimeDbContextFactory<DiskCheckerDbContext>
{
    public DiskCheckerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DiskCheckerDbContext>();
        options.UseSqlite("Data Source=diskchecker-design.db");
        return new DiskCheckerDbContext(options.Options);
    }
}
