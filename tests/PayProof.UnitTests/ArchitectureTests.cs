using NetArchTest.Rules;
using PayProof.Application.Invoices;
using PayProof.Domain.Invoicing;

namespace PayProof.UnitTests;

/// <summary>Clean Architecture as a test: the build fails if someone points a dependency the wrong way.</summary>
public class ArchitectureTests
{
    [Fact]
    public void Domain_depends_on_nothing() =>
        Types.InAssembly(typeof(Invoice).Assembly).ShouldNot()
            .HaveDependencyOnAny("PayProof.Application", "PayProof.Infrastructure", "Microsoft.EntityFrameworkCore", "MediatR", "RabbitMQ", "Microsoft.AspNetCore")
            .GetResult().IsSuccessful.ShouldBeTrue();

    [Fact]
    public void Application_does_not_know_the_infrastructure() =>
        Types.InAssembly(typeof(UploadInvoice).Assembly).ShouldNot()
            .HaveDependencyOnAny("PayProof.Infrastructure", "PayProof.Api", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.Data.SqlClient", "RabbitMQ", "OpenAI", "Microsoft.AspNetCore")
            .GetResult().IsSuccessful.ShouldBeTrue();
}

public class CursorTests
{
    [Fact]
    public void A_cursor_survives_the_round_trip()
    {
        Cursor.Decode(new Cursor(new(2027, 1, 2), 42).Encode()).ShouldBe(new Cursor(new(2027, 1, 2), 42));
        Cursor.Decode(new Cursor(null, 42).Encode()).ShouldBe(new Cursor(null, 42));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not base64!")]
    [InlineData("aGVsbG8=")]
    public void A_damaged_cursor_starts_from_the_beginning(string? text) => Cursor.Decode(text).ShouldBeNull();
}
