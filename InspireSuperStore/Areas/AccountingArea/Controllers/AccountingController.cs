using MainModels.DTOModels;
using MainModels.Models;
using MainModels.Util;
using MarketBal.Repository.AccountingRP;
using MarketBal.Repository.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;
using static MarketBal.Repository.HRM.CustomerRepository;
using static Org.BouncyCastle.Math.EC.ECCurve;

namespace InspireSuperStore.Areas.AccountingArea.Controllers
{
    [Authorize(Roles = UserRolesConstants.Accounts + "," + UserRolesConstants.Admin)]
    [Area("AccountingArea")]
    [Route("[controller]/[action]")]
    public class AccountingController : Controller
    {
        private readonly ISessionService _sessionService;
        PagesViewModel vm = new PagesViewModel();
        private readonly ILogger<AccountingController> _logger;
        private readonly IConfiguration _configuration;
        private readonly JournalsRepository _journalRepo;
        private readonly ChartOfAccountRepo _chartOfAccountRepo;
        private readonly AccountsReceivableRepository _accountreceivable;
        private readonly AccountPayableRP _accountPayableRP;
        private readonly OneDb _onedb;
        private readonly HumanRespourceRepository _hrm;
        private readonly CustomerRepository _customerRepo;
        private readonly IWebHostEnvironment _env;

        public AccountingController(ILogger<AccountingController> logger, IConfiguration configuration, OneDb onedb, ISessionService sessionService, IWebHostEnvironment env)
        {
            _logger = logger;
            _configuration = configuration;
            _onedb = onedb;
            _sessionService = sessionService;
            _env = env;
            _accountreceivable = new AccountsReceivableRepository(_configuration, _onedb, _sessionService);
            _journalRepo = new JournalsRepository(_configuration, _onedb, _sessionService);
            _chartOfAccountRepo = new ChartOfAccountRepo(_configuration, _onedb);
            _accountPayableRP = new AccountPayableRP(_configuration, _onedb, _sessionService);
            _hrm = new HumanRespourceRepository(_configuration, _onedb, _sessionService);
            _customerRepo = new CustomerRepository(_configuration, _onedb, _sessionService);


        }
        public async Task<IActionResult> ChartOfAccounts()
        {
            vm.ChartofAccounts = await _chartOfAccountRepo.GetAllChartOfAccounts();
            return View(vm);
        }

        public async Task<IActionResult> Receivables()
        {
            vm.AccountReceiables = await _accountreceivable.GetReceivables();
            return View(vm);
        }
        public async Task<IActionResult> ReceivablesCustomers(Guid CustomerId)
        {
            vm.AccountReceiables = await _accountreceivable.ReceivablebyCustomer(CustomerId);
            return View(vm);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReceivePayment([FromForm] ReceivePaymentRequest req)
        {
            if (req == null || req.Amount <= 0)
                return Json(new { success = false, message = "Invalid amount." });

            await using var tx = await _onedb.Database.BeginTransactionAsync();
            try
            {
                var ar = await _onedb.AccountReceivables
                    .Include(a => a.Invoice)
                    .FirstOrDefaultAsync(a => a.Arid == req.ArId && a.CustomerId == req.CustomerId);

                if (ar == null)
                    return Json(new { success = false, message = "Receivable record not found." });

                var currentReceived = ar.ReceivedAmount ?? 0m;
                var totalAmount = ar.Amount;
                var currentBalance = totalAmount - currentReceived;

                if (currentBalance <= 0)
                    return Json(new { success = false, message = "This receivable is already settled." });

                if (req.Amount > currentBalance)
                    return Json(new { success = false, message = $"Amount cannot exceed open balance ({currentBalance:N2})." });

                // 1. Update AR & linked Invoice
                ar.ReceivedAmount = currentReceived + req.Amount;
                var newBalance = totalAmount - ar.ReceivedAmount.Value;

                var invoice = ar.Invoice ?? await _onedb.InvoiceMasters
                    .FirstOrDefaultAsync(x => x.InvoiceMasterId == ar.InvoiceId);

                if (newBalance <= 0m)
                {
                    ar.Status = AppConstants.PaymentStatus.Paid.ToString();
                    if (invoice != null) invoice.PaymentStatusId = (int)AppConstants.PaymentStatus.Paid;
                }
                else
                {
                    ar.Status = AppConstants.PaymentStatus.PartiallyPaid.ToString();
                    if (invoice != null) invoice.PaymentStatusId = (int)AppConstants.PaymentStatus.PartiallyPaid;
                }

                // 2. Journal Entry (single atomic commit)
                var voucherNumber = await _journalRepo.GetNewJournalNumber();
                var entryDate = req.PaymentDate?.Date == DateTime.Today
                    ? DateTime.UtcNow
                    : (req.PaymentDate ?? DateTime.UtcNow);

                var invoiceRef = invoice?.InvoiceNo?.ToString() ?? ar.InvoiceId.ToString();
                var methodLabel = string.IsNullOrWhiteSpace(req.PaymentMethod) ? "Cash" : req.PaymentMethod.Trim();
                var noteSuffix = string.IsNullOrWhiteSpace(req.Note) ? "" : $" | Note: {req.Note.Trim()}";

                var journalEntry = new JournalEntry
                {
                    JournalEntryId = Guid.NewGuid(),
                    EntryDate = entryDate,
                    ReferenceNumber = string.IsNullOrWhiteSpace(req.ReferenceNo) ? invoiceRef : req.ReferenceNo.Trim(),
                    Description = $"AR payment ({methodLabel}) for Invoice {invoiceRef}{noteSuffix}",
                    BranchId = ar.BranchId,
                    SourceModule = "AR Payment",
                    CreatedBy = _sessionService.SessionUser.Id,
                    CreatedAt = DateTime.UtcNow,
                    EntryNumber = voucherNumber
                };

                var debitCoaId = ResolvePaymentCoaId(methodLabel); // map Cash / Bank / Card / Cheque

                _onedb.JournalEntries.Add(journalEntry);
                _onedb.JournalLines.AddRange(
                    new JournalLine
                    {
                        JournalLineId = Guid.NewGuid(),
                        JournalEntryId = journalEntry.JournalEntryId,
                        CoaId = debitCoaId,
                        Description = $"{methodLabel} received for {invoiceRef}",
                        Debit = req.Amount,
                        Credit = 0m
                    },
                    new JournalLine
                    {
                        JournalLineId = Guid.NewGuid(),
                        JournalEntryId = journalEntry.JournalEntryId,
                        CoaId = AppConstants.CoaAccounts.AccountsReceivable,
                        Description = $"Payment applied to AR {req.ArId}",
                        Debit = 0m,
                        Credit = req.Amount
                    }
                );

                // Optional: also insert an AccountReceivablePayment / ReceiptHistory row here if you have one
                var payment = new AccountReceivablePayment
                {
                    PaymentId = Guid.NewGuid(),
                    ArId = ar.Arid,
                    CustomerId = ar.CustomerId,
                    InvoiceId = ar.InvoiceId,
                    BranchId = ar.BranchId,
                    JournalEntryId = journalEntry.JournalEntryId,
                    Amount = req.Amount,
                    PaymentMethod = methodLabel,
                    PaymentDate = entryDate,
                    ReferenceNo = string.IsNullOrWhiteSpace(req.ReferenceNo) ? invoiceRef : req.ReferenceNo.Trim(),
                    Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
                    Status = "Posted",
                    IsVoided = false,
                    CreatedBy = _sessionService.SessionUser.Id,
                    CreatedAt = DateTime.UtcNow
                };

                _onedb.AccountReceivablePayments.Add(payment);
                await _onedb.SaveChangesAsync();
                await tx.CommitAsync();

                return Json(new
                {
                    success = true,
                    newBalance,
                    status = ar.Status,
                    receivedAmount = ar.ReceivedAmount,
                    totalAmount,
                    journalEntryId = journalEntry.JournalEntryId,
                    message = "Payment and journal entry saved."
                });
            }
            catch (DbUpdateConcurrencyException)
            {
                await tx.RollbackAsync();
                return Json(new { success = false, message = "Record was updated by another user. Refresh and try again." });
            }
            catch (Exception)
            {
                await tx.RollbackAsync();
                // TODO: log exception with ILogger
                return Json(new { success = false, message = "Failed to record payment." });
            }
        }
        //[HttpPost]
        //[ValidateAntiForgeryToken]
        //public async Task<IActionResult> ReceivePayment(Guid arId, Guid customerId, decimal amount)
        //{
        //    try
        //    {


        //        if (amount <= 0) return Json(new { success = false, message = "Invalid amount" });

        //        var ar = await _onedb.AccountReceivables.FirstOrDefaultAsync(a => a.Arid == arId && a.CustomerId == customerId);
        //        if (ar == null) return Json(new { success = false, message = "Receivable record not found" });

        //        // Update AR
        //        ar.ReceivedAmount = (ar.ReceivedAmount ?? 0M) + amount;
        //        var invoice = _onedb.InvoiceMasters.Where(x => x.InvoiceMasterId == ar.InvoiceId).FirstOrDefault();

        //        // update status
        //        if (ar.ReceivedAmount >= ar.Amount)
        //        {
        //            ar.Status = AppConstants.PaymentStatus.Paid.ToString();

        //            // Also update linked invoice (fully paid)
        //            if (invoice != null)
        //            {
        //                invoice.PaymentStatusId = (int)AppConstants.PaymentStatus.Paid;
        //            }
        //        }
        //        else if (ar.ReceivedAmount > 0)
        //        {
        //            ar.Status = AppConstants.PaymentStatus.PartiallyPaid.ToString();

        //            // Invoice partially paid
        //            if (invoice != null)
        //            {
        //                invoice.PaymentStatusId = (int)AppConstants.PaymentStatus.PartiallyPaid;
        //            }
        //        }
        //        else
        //        {
        //            ar.Status = AppConstants.PaymentStatus.Pending.ToString();

        //            // Invoice still unpaid
        //            if (invoice != null)
        //            {
        //                invoice.PaymentStatusId = (int)AppConstants.PaymentStatus.Pending;
        //            }
        //        }
        //        // Save AR first (so we have latest balance)
        //        await _onedb.SaveChangesAsync();
        //        var newVoucherNumber = await _journalRepo.GetNewJournalNumber();
        //        // Create Journal Entry and JournalLines (use your accounting repo/service ideally)
        //        var journalEntry = new JournalEntry
        //        {
        //            JournalEntryId = Guid.NewGuid(),
        //            EntryDate = DateTime.UtcNow,
        //            ReferenceNumber = ar.Invoice.InvoiceNo?.ToString(),
        //            Description = $"Payment received for Invoice {ar.InvoiceId}",
        //            BranchId = ar.BranchId,
        //            SourceModule = "AR Payment",
        //            CreatedBy = _sessionService.SessionUser.Id,
        //            CreatedAt = DateTime.UtcNow,
        //            EntryNumber = newVoucherNumber
        //        };
        //        _onedb.JournalEntries.Add(journalEntry);

        //        // Debit: Cash/Bank (use a mapped COA id for Cash)
        //        _onedb.JournalLines.Add(new JournalLine
        //        {
        //            JournalLineId = Guid.NewGuid(),
        //            JournalEntryId = journalEntry.JournalEntryId,
        //            CoaId = AppConstants.CoaAccounts.CashOnHand,
        //            Description = "Cash received",
        //            Debit = amount,
        //            Credit = 0
        //        });

        //        // Credit: Accounts Receivable
        //        _onedb.JournalLines.Add(new JournalLine
        //        {
        //            JournalLineId = Guid.NewGuid(),
        //            JournalEntryId = journalEntry.JournalEntryId,
        //            CoaId = AppConstants.CoaAccounts.AccountsReceivable,
        //            Description = $"Payment applied to AR {arId}",
        //            Debit = 0,
        //            Credit = amount
        //        });

        //        await _onedb.SaveChangesAsync();

        //        var newBalance = ar.Amount - ar.ReceivedAmount;

        //        return Json(new
        //        {
        //            success = true,
        //            newBalance = newBalance,
        //            status = ar.Status,
        //            receivedAmount = ar.ReceivedAmount,
        //            totalAmount = ar.Amount
        //        });
        //    }
        //    catch (Exception ex)
        //    {

        //        throw;
        //    }
        //}


        #region Payables
        public async Task<IActionResult> Payables()
        {
            vm.AccountPayables = await _accountPayableRP.GetPayAbles();
            return View(vm);
        }

        public async Task<IActionResult> PayablesSuppliers(int SupplierId)
        {
            vm.AccountPayables = await _accountPayableRP.PayableToSupplier(SupplierId);
            return View(vm);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> PayPayment(Guid apId, int supplierId, decimal amount)
        {
            try
            {


                if (amount <= 0) return Json(new { success = false, message = "Invalid amount" });

                var ap = await _onedb.AccountPayables.FirstOrDefaultAsync(a => a.Apid == apId && a.SupplierId == supplierId);
                if (ap == null) return Json(new { success = false, message = "Receivable record not found" });

                // Update AP
                ap.PaidAmount = (ap.PaidAmount ?? 0M) + amount;
                var invoice = _onedb.PurchaseMasters.Where(x => x.PurchaseMasterId == ap.PurchaseId).FirstOrDefault();

                // update status
                if (ap.PaidAmount >= ap.Amount)
                {
                    ap.Status = AppConstants.PaymentStatus.Paid.ToString();

                    // Also update linked invoice (fully paid)
                    if (invoice != null)
                    {
                        invoice.Status = (int)AppConstants.PaymentStatus.Paid;
                    }
                }
                else if (ap.PaidAmount > 0)
                {
                    ap.Status = AppConstants.PaymentStatus.PartiallyPaid.ToString();

                    // Invoice partially paid
                    if (invoice != null)
                    {
                        invoice.Status = (int)AppConstants.PaymentStatus.PartiallyPaid;
                    }
                }
                else
                {
                    ap.Status = AppConstants.PaymentStatus.Pending.ToString();

                    // Invoice still unpaid
                    if (invoice != null)
                    {
                        invoice.Status = (int)AppConstants.PaymentStatus.Pending;
                    }
                }
                // Save AP first (so we have latest balance)
                await _onedb.SaveChangesAsync();
                var newVoucherNumber = await _journalRepo.GetNewJournalNumber();
                // Create Journal Entry and JournalLines (use your accounting repo/service ideally)
                var journalEntry = new JournalEntry
                {
                    JournalEntryId = Guid.NewGuid(),
                    EntryDate = DateTime.UtcNow,
                    ReferenceNumber = invoice.PurchaseNumber,
                    Description = $"Payment made for Purchase Invoice {invoice.PurchaseNumber}",
                    BranchId = ap.BranchId,
                    SourceModule = "AP Payment",
                    CreatedBy = _sessionService.SessionUser.Id,
                    CreatedAt = DateTime.UtcNow,
                    EntryNumber = newVoucherNumber
                };
                _onedb.JournalEntries.Add(journalEntry);

                // Debit: Cash/Bank (use a mapped COA id for Cash)
                _onedb.JournalLines.Add(new JournalLine
                {
                    JournalLineId = Guid.NewGuid(),
                    JournalEntryId = journalEntry.JournalEntryId,
                    CoaId = AppConstants.CoaAccounts.AccountsPayable, // 👈 Payable COA
                    Description = $"Payment against Supplier {ap.SupplierId}",
                    Debit = amount,
                    Credit = 0
                });

                // Credit: Cash/Bank (outflow of funds)
                _onedb.JournalLines.Add(new JournalLine
                {
                    JournalLineId = Guid.NewGuid(),
                    JournalEntryId = journalEntry.JournalEntryId,
                    CoaId = AppConstants.CoaAccounts.CashOnHand, // or Bank if paid via bank
                    Description = "Cash/Bank payment made",
                    Debit = 0,
                    Credit = amount
                });


                await _onedb.SaveChangesAsync();

                var newBalance = ap.Amount - ap.PaidAmount;

                return Json(new
                {
                    success = true,
                    newBalance = newBalance,
                    status = ap.Status,
                    receivedAmount = ap.PaidAmount,
                    totalAmount = ap.Amount
                });
            }
            catch (Exception ex)
            {

                throw;
            }
        }




        #endregion
        public async Task<IActionResult> JournalEntries()
        {
            vm.JournalEnteries = await _journalRepo.GetAllJournalEntries();
            return View(vm);
        }
        private int ResolvePaymentCoaId(string? paymentMethod)
        {
            var normalized = (paymentMethod ?? string.Empty).Trim().ToLowerInvariant();

            return normalized switch
            {
                "cash" => AppConstants.CoaAccounts.CashOnHand,
                "bank" or "bank transfer" or "transfer" or "wire" => AppConstants.CoaAccounts.BankAccounts,
                "card" or "pos" or "credit card" or "debit card" => AppConstants.CoaAccounts.BankAccounts, // or a dedicated CardClearing CoaId
                "cheque" or "check" => AppConstants.CoaAccounts.BankAccounts, // or CashOnHand if you don't track separately
                _ => AppConstants.CoaAccounts.CashOnHand
            };
        }

        public IActionResult TrialBalance()
        {

            return View(vm);
        }

        public async Task<IActionResult> _GetTrialBalance(DateTime? fromDate, DateTime? toDate)
        {
            vm.TrialBalances = await _chartOfAccountRepo.GetTrialBalances(fromDate, toDate);
            ViewBag.FromDate = fromDate.Value.ToShortDateString();
            ViewBag.ToDate = toDate.Value.ToShortDateString();

            return View(vm);
        }


        public async Task<IActionResult> Ledger()
        {
            vm.ChartofAccounts = await _chartOfAccountRepo.GetChildChartOfAccounts();
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> GetLedger(int coaId, DateTime? from, DateTime? to)
        {
            var ledger = await _chartOfAccountRepo.GetLedger(coaId, from, to);
            return Json(ledger);
        }

        [HttpGet]
        public async Task<IActionResult> CustomerStatements()
        {
            vm.Customers = await _hrm.GetAllActiveCustomers();
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> CustomerStatementData(Guid customerId,DateTime? from = null,DateTime? to = null,bool includeCashSales = false,bool includeVoided = false)
        {
            var statement = await _customerRepo.GetCustomerData(customerId, from, to, includeCashSales, includeVoided);
            if (statement == null)
                return Json(new { success = false, message = "Failed to load customer statement." });

            if (!statement.Success)
                return Json(new { success = false, message = statement.Message ?? "Customer is required." });

            return Json(new
            {
                success = true,
                summary = new
                {
                    openingBalance = statement.Summary.OpeningBalance,
                    totalDebits = statement.Summary.TotalDebits,
                    totalCredits = statement.Summary.TotalCredits,
                    closingBalance = statement.Summary.ClosingBalance
                },
                entries = statement.Entries.Select(r => new
                {
                    entryDate = r.EntryDate,
                    entryType = r.EntryType,
                    referenceNo = r.ReferenceNo,
                    paymentMethod = r.PaymentMethod,
                    description = r.Description,
                    debit = r.Debit,
                    credit = r.Credit,
                    runningBalance = r.RunningBalance,
                    journalEntryId = r.JournalEntryId,
                    paymentId = r.PaymentId,
                    isVoided = r.IsVoided
                })
            });
        }

        [HttpGet]
        public async Task<IActionResult> PrintCustomerStatement(
      Guid customerId,
      DateTime? from = null,
      DateTime? to = null,
      bool includeCashSales = false,
      bool includeVoided = false)
        {
            if (customerId == Guid.Empty)
                return BadRequest("Customer is required.");

            var statement = await _customerRepo.GetCustomerData(customerId, from, to, includeCashSales, includeVoided);
            if (statement == null || !statement.Success)
                return NotFound(statement?.Message ?? "Statement data not found.");
           var customer = await _hrm.GetCustomer(customerId);
            var customerName = customer != null
                ? $"{customer.Person.FirstName} {customer.Person.LastName}".Trim()
                : "Customer";

            var pdfBytes = await _customerRepo.GenerateCustomerStatementPdf(
                statement,
                customerName,
                customer?.Person.Email,
                from,
                to,
                includeCashSales,
                includeVoided,
                _env);

            var fileName = $"CustomerStatement_{customerId:N}_{DateTime.UtcNow:yyyyMMdd}.pdf";
            return File(pdfBytes, "application/pdf", fileName);
        }







        //public IActionResult Receivables_Payments()
        //{
        //    return View();
        //}

        //public IActionResult Receivables_Statements()
        //{
        //    return View();
        //}


        //public IActionResult Payables_Suppliers()
        //{
        //    return View();
        //}

        //public IActionResult Payables_Bills()
        //{
        //    return View();
        //}

        //public IActionResult Payables_Payments()
        //{
        //    return View();
        //}

        //public IActionResult Payables_Statements()
        //{
        //    return View();
        //}


        //public IActionResult Taxation()
        //{
        //    return View();
        //}


        //public IActionResult Reconciliation()
        //{
        //    return View();
        //}
    }

}
