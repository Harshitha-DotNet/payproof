using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PayProof.Infrastructure.Persistence;

/// <summary>Used only by "dotnet ef migrations add". It never connects.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PayProofDbContext>
{
    public PayProofDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PayProofDbContext>().UseSqlServer("Server=design-time-only", o => o.UseCompatibilityLevel(170)).Options);
}
