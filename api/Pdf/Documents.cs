using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Pdf;

/// <summary>The committee letterhead. The administrator edits it in the app; appsettings.json is only the fallback.</summary>
public record CommitteeInfo(string Name, string Village, string Region, string Phones, string Email)
{
    public static CommitteeInfo From(IConfiguration c) => new(
        c["Committee:Name"] ?? "", c["Committee:Village"] ?? "", c["Committee:Region"] ?? "",
        c["Committee:Phones"] ?? "", c["Committee:Email"] ?? "");
}

/// <summary>Data printed on one bill or receipt.</summary>
public class CustomerBlock
{
    public string TapId { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string Kabilo { get; set; } = "";
}

internal static class DocStyle
{
    public const string Blue = "#0E5E8C";
    public const string Grey = "#4A5566";

    public static void Letterhead(IContainer container, CommitteeInfo c, string title)
    {
        container.Column(col =>
        {
            col.Item().AlignCenter().Text(c.Name.ToUpperInvariant()).Bold().FontSize(9).FontColor(Blue);
            col.Item().AlignCenter().Text(c.Village).FontSize(7.5f);
            col.Item().AlignCenter().Text(c.Region).FontSize(7.5f);
            col.Item().AlignCenter().Text($"Tel: {c.Phones} · {c.Email}").FontSize(7).FontColor(Grey);
            col.Item().PaddingTop(6).AlignCenter().Text(title).Bold().FontSize(11);
            col.Item().PaddingTop(4).LineHorizontal(0.75f).LineColor(Blue);
        });
    }

    public static void Row(ColumnDescriptor col, string label, string value, bool bold = false)
    {
        col.Item().Row(row =>
        {
            row.RelativeItem().Text(label).FontColor(Grey);
            var text = row.RelativeItem().AlignRight().Text(value);
            if (bold) text.Bold();
        });
    }

    public static string D(decimal amount) => $"D{amount:#,0.##}";
}

/// <summary>Monthly water bill, A6, created after a reading is confirmed.</summary>
public class BillDocument(CommitteeInfo committee, CustomerBlock customer, BillRow bill, decimal earlierUnpaid, decimal totalDue)
    : IDocument
{
    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        page.Size(PageSizes.A6);
        page.Margin(18);
        page.DefaultTextStyle(t => t.FontSize(8.5f));
        page.Header().Element(c => DocStyle.Letterhead(c, committee, $"Monthly water bill · {PeriodText.Long(bill.Period)}"));
        page.Content().PaddingTop(8).Column(col =>
        {
            col.Spacing(3);
            DocStyle.Row(col, "Bill no.", $"{bill.Period}/{bill.TapId}");
            DocStyle.Row(col, "Customer", customer.HouseholdName, true);
            DocStyle.Row(col, "Compound", $"{customer.CompoundNo} {customer.CompoundName}");
            DocStyle.Row(col, "Kabilo", customer.Kabilo);
            DocStyle.Row(col, "Tap ID", customer.TapId);
            col.Item().PaddingVertical(3).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
            DocStyle.Row(col, "Previous reading", bill.PreviousReading.ToString());
            DocStyle.Row(col, "Current reading", bill.CurrentReading.ToString());
            DocStyle.Row(col, "Units consumed", bill.Units.ToString());
            DocStyle.Row(col, "Price per unit", DocStyle.D(bill.Rate));
            DocStyle.Row(col, "This month", DocStyle.D(bill.Amount), true);
            DocStyle.Row(col, "Unpaid from earlier", DocStyle.D(earlierUnpaid));
            col.Item().PaddingVertical(3).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
            DocStyle.Row(col, "TOTAL DUE", DocStyle.D(totalDue), true);
            DocStyle.Row(col, "Pay by", bill.DueDate.ToString("d MMMM yyyy"));
            DocStyle.Row(col, "Status", bill.PaymentStatus.Replace('_', ' ').ToUpperInvariant(), true);
        });
        page.Footer().AlignCenter().Text($"Reading recorded by {bill.ReadBy} on {bill.ReadAt:d MMM yyyy}")
            .FontSize(6.5f).FontColor(DocStyle.Grey);
    });
}

/// <summary>Payment receipt, A6, created when a payment is recorded.</summary>
public class ReceiptDocument(CommitteeInfo committee, CustomerBlock customer, PaymentRow payment,
    IEnumerable<string> paidFor, decimal balanceNow) : IDocument
{
    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        page.Size(PageSizes.A6);
        page.Margin(18);
        page.DefaultTextStyle(t => t.FontSize(8.5f));
        var title = payment.PaymentType == "reconnection_fee" ? "Reconnection fee receipt" : "Payment receipt";
        page.Header().Element(c => DocStyle.Letterhead(c, committee, $"{title} No. {payment.ReceiptNo:00000}"));
        page.Content().PaddingTop(8).Column(col =>
        {
            col.Spacing(3);
            DocStyle.Row(col, "Date", payment.PaidOn.ToString("d MMMM yyyy"));
            DocStyle.Row(col, "Received from", customer.HouseholdName, true);
            DocStyle.Row(col, "Compound", $"{customer.CompoundNo} {customer.CompoundName}");
            DocStyle.Row(col, "Kabilo", customer.Kabilo);
            DocStyle.Row(col, "Tap ID", customer.TapId);
            col.Item().PaddingVertical(3).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
            DocStyle.Row(col, "Being payment for", string.Join(", ", paidFor));
            DocStyle.Row(col, "Method", payment.Method.Replace('_', ' '));
            if (!string.IsNullOrWhiteSpace(payment.Reference)) DocStyle.Row(col, "Reference", payment.Reference);
            DocStyle.Row(col, "AMOUNT PAID", DocStyle.D(payment.Amount), true);
            DocStyle.Row(col, "Balance remaining", DocStyle.D(balanceNow), true);
            if (payment.Reversed)
                col.Item().PaddingTop(6).AlignCenter().Text("THIS PAYMENT HAS BEEN REVERSED").Bold().FontColor(Colors.Red.Darken2);
        });
        page.Footer().AlignCenter().Text($"Received by {payment.ReceivedBy}").FontSize(6.5f).FontColor(DocStyle.Grey);
    });
}

/// <summary>All payments received in one month for the whole community, A4.</summary>
public class PaymentsReportDocument(CommitteeInfo committee, string period, IReadOnlyList<PaymentReportLine> lines)
    : IDocument
{
    private static string TypeName(string t) => t switch
    {
        "water_bill" => "Water bill",
        "reconnection_fee" => "Reconnection fee",
        "connection_fee" => "Connection fee",
        _ => "Other"
    };

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(28);
        page.DefaultTextStyle(t => t.FontSize(8));
        page.Header().Element(c => DocStyle.Letterhead(c, committee,
            $"Monthly payments report · {PeriodText.Long(period)} · All Sotokoi"));

        page.Content().PaddingTop(10).Column(col =>
        {
            col.Spacing(10);
            if (lines.Count == 0)
                col.Item().Text("No payments were recorded this month.").Italic();

            foreach (var group in lines.GroupBy(l => l.Kabilo))
            {
                col.Item().Text($"{group.Key} Kabilo").Bold().FontSize(10).FontColor(DocStyle.Blue);
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(42); c.ConstantColumn(52); c.ConstantColumn(70);
                        c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(1.4f);
                        c.ConstantColumn(58); c.ConstantColumn(52); c.RelativeColumn(1.5f);
                    });
                    table.Header(h =>
                    {
                        foreach (var name in new[] { "Receipt", "Date", "Tap ID", "Household", "Compound", "Type", "Method", "Amount", "Received by" })
                            h.Cell().Background(Colors.Grey.Lighten3).Padding(3).Text(name).Bold();
                    });
                    foreach (var l in group)
                    {
                        table.Cell().Element(Cell).Text(l.ReceiptNo.ToString("00000"));
                        table.Cell().Element(Cell).Text(l.PaidOn.ToString("dd/MM"));
                        table.Cell().Element(Cell).Text(l.TapId);
                        table.Cell().Element(Cell).Text(l.HouseholdName);
                        table.Cell().Element(Cell).Text($"{l.CompoundNo} {l.CompoundName}");
                        table.Cell().Element(Cell).Text(TypeName(l.PaymentType) + (l.Amount < 0 ? " (reversal)" : ""));
                        table.Cell().Element(Cell).Text(l.Method.Replace('_', ' '));
                        table.Cell().Element(Cell).AlignRight().Text(DocStyle.D(l.Amount));
                        table.Cell().Element(Cell).Text(l.ReceivedBy);
                    }
                });
                col.Item().AlignRight().Text($"{group.Key} subtotal: {DocStyle.D(group.Sum(l => l.Amount))}").Bold();
            }

            // Summary for the whole community
            col.Item().PaddingTop(6).LineHorizontal(0.75f).LineColor(DocStyle.Blue);
            col.Item().Text("Summary · All Sotokoi").Bold().FontSize(10);
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("By payment type").Bold();
                    foreach (var g in lines.GroupBy(l => l.PaymentType))
                        c.Item().Text($"{TypeName(g.Key)}: {DocStyle.D(g.Sum(l => l.Amount))}");
                });
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("By method").Bold();
                    foreach (var g in lines.GroupBy(l => l.Method))
                        c.Item().Text($"{g.Key.Replace('_', ' ')}: {DocStyle.D(g.Sum(l => l.Amount))}");
                });
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("Totals").Bold();
                    c.Item().Text($"Payments recorded: {lines.Count(l => l.Amount > 0)}");
                    c.Item().Text($"Households that paid: {lines.Where(l => l.Amount > 0).Select(l => l.TapId).Distinct().Count()}");
                    c.Item().Text($"GRAND TOTAL: {DocStyle.D(lines.Sum(l => l.Amount))}").Bold().FontSize(10);
                });
            });
        });

        page.Footer().Row(row =>
        {
            row.RelativeItem().Text($"Generated {DateTime.UtcNow:d MMM yyyy HH:mm} UTC").FontSize(7).FontColor(DocStyle.Grey);
            row.RelativeItem().AlignRight().Text(t =>
            {
                t.Span("Page ").FontSize(7);
                t.CurrentPageNumber().FontSize(7);
                t.Span(" of ").FontSize(7);
                t.TotalPages().FontSize(7);
            });
        });
    });

    private static IContainer Cell(IContainer c) =>
        c.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(2).PaddingHorizontal(3);
}
