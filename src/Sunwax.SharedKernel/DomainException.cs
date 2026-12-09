namespace Sunwax.SharedKernel;

/// <summary>Fachlicher Fehler, wird von der API als 400/409 mit Problem Details ausgegeben.</summary>
public class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class NotFoundException(string message) : DomainException("not_found", message);
