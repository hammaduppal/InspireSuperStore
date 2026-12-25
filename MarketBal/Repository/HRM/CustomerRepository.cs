using MainModels;
using MainModels.DTOModels;
using MainModels.Models;
using MainModels.Util;
using MarketBal.Helper;
using MarketBal.Helper.PDF.OMS.Data.Repositories.PDFGenerate;
using MarketBal.Repository.Products;
using Microsoft.EntityFrameworkCore;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using System.Text;

namespace MarketBal.Repository.HRM
{
    public class CustomerRepository
    {
        private readonly ISessionService _sessionService;
        private readonly IConfiguration _config;
        private readonly DBManager _db;
        private readonly ApiMethods _api;
        private readonly OneDb _onedb;
        private readonly AttributeRepository _attrib;
        public CustomerRepository(IConfiguration config, OneDb oneDb, ISessionService sessionService)
        {
            _config = config;
            _db = new DBManager(_config);
            _api = new ApiMethods();
            _onedb = oneDb;
            _sessionService = sessionService;
            _attrib = new AttributeRepository(_config, _onedb, _sessionService);
        }

        public async Task<CustomerStatementResultDto> GetCustomerData(
       Guid customerId,
       DateTime? from = null,
       DateTime? to = null,
       bool includeCashSales = false,
       bool includeVoided = false)
        {
            if (customerId == Guid.Empty)
            {
                return new CustomerStatementResultDto
                {
                    Success = false,
                    Message = "Customer is required."
                };
            }

            const int CashPaymentMethodId = 1; 

            var fromDate = from?.Date;
            var toDateExclusive = to?.Date.AddDays(1);

            // 1. Payments from Accounting.AccountReceivablePayments
            var paymentQuery = _onedb.AccountReceivablePayments
                .AsNoTracking()
                .Where(p => p.CustomerId == customerId);

            if (!includeVoided)
                paymentQuery = paymentQuery.Where(p => !p.IsVoided);

            var payments = await paymentQuery
                .Select(p => new
                {
                    p.PaymentId,
                    p.JournalEntryId,
                    p.InvoiceId,
                    EntryDate = p.PaymentDate,
                    p.CreatedAt,
                    p.Amount,
                    p.PaymentMethod,
                    p.ReferenceNo,
                    p.Note,
                    p.Status,
                    p.IsVoided,
                    p.VoidedAt
                })
                .ToListAsync();

            // 2. Invoices (credit/receivable by default; optional cash invoices)
            var invoiceQuery = _onedb.InvoiceMasters
                .AsNoTracking()
                .Where(i => i.CustomerId == customerId && i.IsCancelled != true);

            if (!includeCashSales)
                invoiceQuery = invoiceQuery.Where(i => i.PaymentMethodId != CashPaymentMethodId);

            var invoices = await invoiceQuery
                .Select(i => new
                {
                    i.InvoiceMasterId,
                    EntryDate = i.InvoiceDate,
                    i.CreatedDate,
                    i.GrandTotal,
                    i.InvoiceNo,
                    i.PaymentMethodId,
                   
                })
                .ToListAsync();

            // 3. Build unified ledger rows
            var rows = new List<StatementEntryDto>();

            foreach (var inv in invoices)
            {
                var isCashSale = inv.PaymentMethodId == CashPaymentMethodId;
                var entryDate = inv.CreatedDate ?? inv.CreatedDate;

                rows.Add(new StatementEntryDto
                {
                    EntryDate = entryDate.Value,
                    SortCreatedAt = inv.CreatedDate.Value,
                    EntryType = isCashSale ? "Cash Invoice" : "Invoice",
                    ReferenceNo = inv.InvoiceNo,
                    PaymentMethod = null,
                    Description = isCashSale ? "Cash sale invoice" : "Credit invoice",
                    Debit = inv.GrandTotal.Value,
                    Credit = isCashSale ? inv.GrandTotal.Value:0m , // net zero balance impact for cash sales
                    PaymentId = null,
                    IsVoided = false
                });
            }

            foreach (var p in payments)
            {
                rows.Add(new StatementEntryDto
                {
                    EntryDate = p.EntryDate,
                    SortCreatedAt = p.CreatedAt,
                    EntryType = "Payment",
                    ReferenceNo = p.ReferenceNo,
                    PaymentMethod = p.PaymentMethod,
                    Description = string.IsNullOrWhiteSpace(p.Note) ? p.Status : p.Note,
                    Debit = 0m,
                    Credit = p.IsVoided ? 0m : p.Amount,
                    JournalEntryId = p.JournalEntryId,
                    PaymentId = p.PaymentId,
                    IsVoided = p.IsVoided
                });

                if (includeVoided && p.IsVoided)
                {
                    rows.Add(new StatementEntryDto
                    {
                        EntryDate = p.VoidedAt ?? p.EntryDate,
                        SortCreatedAt = p.VoidedAt ?? p.CreatedAt,
                        EntryType = "Void",
                        ReferenceNo = p.ReferenceNo,
                        PaymentMethod = p.PaymentMethod,
                        Description = "Payment voided / reversed",
                        Debit = p.Amount,
                        Credit = 0m,
                        JournalEntryId = p.JournalEntryId,
                        PaymentId = p.PaymentId,
                        IsVoided = true
                    });
                }
            }

            // 4. Sort chronologically and compute Opening + Running Balance
            var ordered = rows
                .OrderBy(r => r.EntryDate)
                .ThenBy(r => r.SortCreatedAt)
                .ToList();

            decimal openingBalance = 0m;
            if (fromDate.HasValue)
            {
                openingBalance = ordered
                    .Where(r => r.EntryDate < fromDate.Value && !r.IsVoided)
                    .Sum(r => r.Debit - r.Credit);
            }

            var filtered = ordered.AsEnumerable();
            if (fromDate.HasValue)
                filtered = filtered.Where(r => r.EntryDate >= fromDate.Value);
            if (toDateExclusive.HasValue)
                filtered = filtered.Where(r => r.EntryDate < toDateExclusive.Value);

            var filteredList = filtered.ToList();
            decimal running = openingBalance;
            decimal totalDebits = 0m;
            decimal totalCredits = 0m;

            foreach (var r in filteredList)
            {
                if (!r.IsVoided)
                {
                    running += r.Debit - r.Credit;
                    totalDebits += r.Debit;
                    totalCredits += r.Credit;
                }
                r.RunningBalance = running;
            }

            return new CustomerStatementResultDto
            {
                Success = true,
                Summary = new StatementSummaryDto
                {
                    OpeningBalance = openingBalance,
                    TotalDebits = totalDebits,
                    TotalCredits = totalCredits,
                    ClosingBalance = running
                },
                Entries = filteredList
            };
        }

        public async Task<byte[]> GenerateCustomerStatementPdf(CustomerStatementResultDto statement,string customerName,string? customerEmail,DateTime? from,DateTime? to,bool includeCashSales,bool includeVoided,IWebHostEnvironment env)
        {
            try
            {
                string imageUrl = _sessionService.SystemPreferences.CompanyLogoUrl;
                string base64Logo = "";

                if (!string.IsNullOrEmpty(imageUrl))
                {
                    // Combine wwwroot path + your file path
                    string fullPath = Path.Combine("", imageUrl.TrimStart('/'));

                    if (System.IO.File.Exists(fullPath))
                    {
                        var bytes = System.IO.File.ReadAllBytes(fullPath);
                        string base64 = Convert.ToBase64String(bytes);

                        // detect extension
                        string ext = Path.GetExtension(fullPath)?.ToLower() switch
                        {
                            ".jpg" or ".jpeg" => "jpeg",
                            ".gif" => "gif",
                            ".bmp" => "bmp",
                            ".webp" => "webp",
                            _ => "png"
                        };

                        base64Logo = $"data:image/{ext};base64,{base64}";
                    }
                }
               

                var companyName = System.Net.WebUtility.HtmlEncode(
                    _sessionService.SystemPreferences?.CompanyName ?? "Company");
                var branchPhone = System.Net.WebUtility.HtmlEncode(
                    AppDataUtility.SessionUser?.Person?.Branch?.Phone ?? "");
                var branchEmail = System.Net.WebUtility.HtmlEncode(
                    AppDataUtility.SessionUser?.Person?.Branch?.Email ?? "");

                var periodText = (from.HasValue || to.HasValue)
                    ? $"{(from?.ToString("dd MMM yyyy") ?? "Start")} - {(to?.ToString("dd MMM yyyy") ?? "Present")}"
                    : "All Dates";

                var rowsSb = new StringBuilder();
                if (statement.Entries.Count == 0)
                {
                    rowsSb.Append("<tr><td colspan='7' class='text-center text-muted py-3'>No statement entries found.</td></tr>");
                }
                else
                {
                    foreach (var r in statement.Entries)
                    {
                        var rowClass = r.IsVoided ? "statement-voided" : "";
                        var debitText = r.Debit > 0 ? r.Debit.ToString("N2") : "-";
                        var creditText = r.Credit > 0 ? r.Credit.ToString("N2") : "-";
                        var methodBadge = !string.IsNullOrWhiteSpace(r.PaymentMethod)
                            ? $"<strong>{System.Net.WebUtility.HtmlEncode(r.PaymentMethod)}</strong> "
                            : "";

                        rowsSb.Append($@"
                <tr class='{rowClass}'>
                    <td style='white-space:nowrap;'>{r.EntryDate:dd MMM yyyy}</td>
                    <td><span class='badge-pill'>{System.Net.WebUtility.HtmlEncode(r.EntryType ?? "")}</span></td>
                    <td class='font-weight-semibold'>{System.Net.WebUtility.HtmlEncode(r.ReferenceNo ?? "-")}</td>
                    <td>{methodBadge}{System.Net.WebUtility.HtmlEncode(r.Description ?? "")}</td>
                    <td class='text-end font-weight-semibold'>{debitText}</td>
                    <td class='text-end font-weight-semibold text-success'>{creditText}</td>
                    <td class='text-end font-weight-bold'>{r.RunningBalance:N2}</td>
                </tr>");
                    }
                }

                var html = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='UTF-8'>
    <style>
        {ReportHelper.GetCustomCSS()}

        @page {{
            size: A4 portrait;
            margin: 12mm;
        }}

        body {{
            font-size: 11px;
            margin: 0;
            padding: 0;
        }}

        .statement-header {{
            display: flex;
            justify-content: space-between;
            align-items: flex-start;
            border-bottom: 2px solid #3f51b5;
            padding-bottom: 10px;
            margin-bottom: 14px;
        }}

        .kpi-grid {{
            display: flex;
            gap: 10px;
            margin-bottom: 14px;
        }}

        .kpi-box {{
            flex: 1;
            border: 1px solid #dee2e6;
            border-radius: 4px;
            padding: 8px 10px;
            background: #f8f9fa;
        }}

        .kpi-label {{
            font-size: 9px;
            text-transform: uppercase;
            color: #6c757d;
            font-weight: 700;
        }}

        .kpi-value {{
            font-size: 14px;
            font-weight: 700;
            margin-top: 2px;
        }}

        table.statement-table {{
            width: 100%;
            border-collapse: collapse;
            font-size: 10.5px;
        }}

        table.statement-table thead {{
            display: table-header-group;
        }}

        table.statement-table th,
        table.statement-table td {{
            border: 1px solid #dee2e6;
            padding: 6px 7px;
            vertical-align: top;
        }}

        table.statement-table th {{
            background: #f1f3f5;
            font-weight: 700;
        }}

        .statement-voided td {{
            color: #6c757d;
            text-decoration: line-through;
        }}

        .badge-pill {{
            display: inline-block;
            padding: 1px 6px;
            border: 1px solid #adb5bd;
            border-radius: 10px;
            font-size: 9px;
        }}

        .statement-footer {{
            margin-top: 14px;
            font-size: 9.5px;
            color: #6c757d;
            text-align: right;
        }}
    </style>
</head>
<body>
    <div class='statement-header'>
        <div class='d-flex' style='align-items:center; gap:10px;'>
            {(string.IsNullOrEmpty(base64Logo) ? "" : $"<img src='{base64Logo}' alt='Logo' style='max-height:52px; max-width:110px;' />")}
            <div>
                <h3 class='m-0' style='font-size:16px;'>{companyName}</h3>
                <div class='text-muted' style='font-size:10px;'>
                    {(string.IsNullOrEmpty(branchPhone) ? "" : $"Phone: {branchPhone} ")}
                    {(string.IsNullOrEmpty(branchEmail) ? "" : $"| Email: {branchEmail}")}
                </div>
            </div>
        </div>
        <div class='text-end' style='font-size:10px;'>
            <div class='font-weight-bold' style='font-size:14px; color:#3f51b5;'>CUSTOMER STATEMENT</div>
            <div><strong>Customer:</strong> {System.Net.WebUtility.HtmlEncode(customerName)}</div>
            {(string.IsNullOrWhiteSpace(customerEmail) ? "" : $"<div><strong>Email:</strong> {System.Net.WebUtility.HtmlEncode(customerEmail)}</div>")}
            <div><strong>Period:</strong> {System.Net.WebUtility.HtmlEncode(periodText)}</div>
            <div><strong>Generated:</strong> {DateTime.Now:dd MMM yyyy HH:mm}</div>
            <div><strong>Filters:</strong> Cash: {(includeCashSales ? "Yes" : "No")} | Voided: {(includeVoided ? "Yes" : "No")}</div>
        </div>
    </div>

    <div class='kpi-grid'>
        <div class='kpi-box'>
            <div class='kpi-label'>Opening Balance</div>
            <div class='kpi-value'>{statement.Summary.OpeningBalance:N2}</div>
        </div>
        <div class='kpi-box'>
            <div class='kpi-label'>Total Debits</div>
            <div class='kpi-value' style='color:#0d6efd;'>{statement.Summary.TotalDebits:N2}</div>
        </div>
        <div class='kpi-box'>
            <div class='kpi-label'>Total Credits</div>
            <div class='kpi-value' class='text-success'>{statement.Summary.TotalCredits:N2}</div>
        </div>
        <div class='kpi-box'>
            <div class='kpi-label'>Closing Balance</div>
            <div class='kpi-value' class='text-danger'>{statement.Summary.ClosingBalance:N2}</div>
        </div>
    </div>

    <table class='statement-table'>
        <thead>
            <tr>
                <th>Date</th>
                <th>Type</th>
                <th>Reference #</th>
                <th>Method / Details</th>
                <th class='text-end'>Debit</th>
                <th class='text-end'>Credit</th>
                <th class='text-end'>Balance</th>
            </tr>
        </thead>
        <tbody>
            {rowsSb}
        </tbody>
    </table>

    <div class='statement-footer'>
        Generated by ERP Billing System
    </div>
</body>
</html>";

                var pdfOptions = new PdfOptions
                {
                    Format = PaperFormat.A4,
                    PrintBackground = true,
                    PreferCSSPageSize = true,
                    MarginOptions = new MarginOptions
                    {
                        Top = "10mm",
                        Bottom = "10mm",
                        Left = "10mm",
                        Right = "10mm"
                    }
                };

                return await new PdfPupetter().GeneratePdfFromHtml(html, pdfOptions);
            }
            catch (Exception ex)
            {
                var detail = System.Net.WebUtility.HtmlEncode(ex.InnerException?.Message ?? ex.Message);
                var fallbackHtml = $@"
<!DOCTYPE html>
<html><head><meta charset='UTF-8'><style>{ReportHelper.GetCustomCSS()}</style></head>
<body><div class='container p-4'><h3>Statement PDF Error</h3><p class='text-danger'>{detail}</p></div></body></html>";

                return await new PdfPupetter().GeneratePdfFromHtml(fallbackHtml, new PdfOptions
                {
                    Format = PaperFormat.A4,
                    PrintBackground = true
                });
            }
        }



        public class CustomerStatementResultDto
        {
            public bool Success { get; set; } = true;
            public string? Message { get; set; }
            public StatementSummaryDto Summary { get; set; } = new();
            public List<StatementEntryDto> Entries { get; set; } = new();
        }

        public class StatementSummaryDto
        {
            public decimal OpeningBalance { get; set; }
            public decimal TotalDebits { get; set; }
            public decimal TotalCredits { get; set; }
            public decimal ClosingBalance { get; set; }
        }

    }
}
