using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Approval.Analysis.Z3;

public static class AnalysisRegistration
{
    /// <summary>Opt-in composition for analysis hosts. Other providers register under their own key.</summary>
    public static IServiceCollection AddCriteriaAnalysis(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = configuration["CriteriaAnalysis:Solver"] ?? "Z3";
        TimeSpan? timeout = null;
        if (configuration["CriteriaAnalysis:TimeoutMs"] is { } raw)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) || ms is < 1 or > 60000)
                throw new ArgumentException("Expected a timeout between 1 and 60000 milliseconds.", nameof(configuration));
            timeout = TimeSpan.FromMilliseconds(ms);
        }
        services.AddKeyedSingleton<IConstraintSolver, Z3ConstraintSolver>("Z3");
        services.AddSingleton(sp =>
            new CriteriaAnalysisService(sp.GetRequiredKeyedService<IConstraintSolver>(provider), timeout));
        return services.AddSingleton<ContextualCriteriaAnalyzer>();
    }
}
