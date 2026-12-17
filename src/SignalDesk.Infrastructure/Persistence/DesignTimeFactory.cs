using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SignalDesk.Infrastructure.Persistence;

/// <summary>Lets `dotnet ef migrations add` build the model without starting the API or reaching a database.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<SignalDeskDbContext>
{
    public SignalDeskDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SignalDeskDbContext>()
            .UseNpgsql("Host=localhost;Port=5436;Database=signaldesk;Username=signaldesk")
            .Options);
}
