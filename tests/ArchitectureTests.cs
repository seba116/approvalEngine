using Xunit;
using Approval;
using Approval.Application;
using Approval.Contracts;
using Approval.Infrastructure;
using Approval.Facade;

public class ArchitectureTests
{
    [Fact]
    public void DomainAndContractsHaveNoApprovalDependencies()
    {
        Assert.DoesNotContain(typeof(Engine).Assembly.GetReferencedAssemblies(), x => x.Name!.StartsWith("Approval."));
        Assert.DoesNotContain(typeof(ApprovalSchema).Assembly.GetReferencedAssemblies(), x => x.Name!.StartsWith("Approval."));
    }

    [Fact]
    public void FacadeImplementsGeneratedServerInterface()
    {
        Assert.True(typeof(IApprovalController).IsAssignableFrom(typeof(ApprovalFacade)));
    }

    [Fact]
    public void ApplicationDoesNotDependOnTransportOrInfrastructure()
    {
        var refs = typeof(ApprovalService).Assembly.GetReferencedAssemblies().Select(x => x.Name).ToArray();
        Assert.DoesNotContain(refs, x => x is "Approval.Api" or "Approval.Contracts" or "Approval.Infrastructure" or "Approval.Facade" || x!.StartsWith("Microsoft.EntityFrameworkCore") || x.StartsWith("Microsoft.AspNetCore"));
    }
}
