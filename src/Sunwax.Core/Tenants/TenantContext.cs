using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Tenants;

public sealed class TenantContext : ITenantContext
{
    public Guid? TenantId { get; set; }
    public string Actor { get; set; } = "system";
    public string? RequestId { get; set; }

    public Guid RequireTenant() =>
        TenantId ?? throw new DomainException("tenant_required", "Kein Mandant gewählt (Header X-Tenant-Id fehlt).");
}
