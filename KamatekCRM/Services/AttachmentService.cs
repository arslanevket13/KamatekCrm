using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Dosya Eki Yönetim Servisi - Dijital Arşiv
    /// Dosyaları AppData/KamatekArchive'e kaydeder ve yönetir.
    /// </summary>
    public class AttachmentService
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IAuthService _authService;
        private readonly ICustomerDocumentService? _customerDocumentService;
        private readonly string _archivePath;

        public AttachmentService(
            IAuthService authService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            ICustomerDocumentService? customerDocumentService = null)
        {
            _authService = authService;
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _customerDocumentService = customerDocumentService;
            
            // Arşiv klasörü (yalnızca müşteri dışı eski varlıklar için yedek): %AppData%/KamatekArchive
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _archivePath = Path.Combine(appData, "KamatekArchive");
            
            // Klasör yoksa oluştur
            if (!Directory.Exists(_archivePath))
            {
                Directory.CreateDirectory(_archivePath);
            }
        }

        /// <summary>
        /// Dosya yükle ve kaydet (Müşteri kapsamlı varlıkları Unified Smart DMS'e delege eder).
        /// </summary>
        public Attachment UploadFile(AttachmentEntityType entityType, int entityId, string sourceFilePath, string? description = null)
        {
            if (!File.Exists(sourceFilePath))
                throw new FileNotFoundException("Kaynak dosya bulunamadı.", sourceFilePath);

            try
            {
                // Dosya güvenlik ve boyut doğrulaması (Magic Bytes + Max 25MB)
                FileSecurityValidator.ValidateAttachment(sourceFilePath);

                if (_customerDocumentService is not null && TryResolveCustomerContext(entityType, entityId, out var customerId, out var category))
                {
                    var uploadRequest = new CustomerDocumentUploadRequest
                    {
                        CustomerId = customerId,
                        Category = category,
                        Title = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                        SourceModule = "AttachmentBridge",
                        SourceEntityType = entityType.ToString(),
                        SourceEntityId = entityId,
                        CapturedByOverride = _authService.CurrentUser?.AdSoyad ?? "Sistem"
                    };

                    var result = Task.Run(() => _customerDocumentService.UploadFromFileAsync(uploadRequest, sourceFilePath))
                        .GetAwaiter()
                        .GetResult();

                    if (!result.IsSuccess || result.Value is null)
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? "Belge Unified DMS'e kaydedilemedi." : result.Error);

                    return MapDocumentToAttachment(result.Value.Document, entityType, entityId);
                }

                var fileInfo = new FileInfo(sourceFilePath);
                var originalFileName = Path.GetFileName(fileInfo.Name);
                var extension = fileInfo.Extension.ToLowerInvariant();
                
                var guidFileName = FileSecurityValidator.GenerateSecureFileName(originalFileName);
                var destinationPath = Path.Combine(_archivePath, guidFileName);

                File.Copy(sourceFilePath, destinationPath, overwrite: true);

                var contentType = GetContentType(extension);

                var attachment = new Attachment
                {
                    EntityType = entityType,
                    EntityId = entityId,
                    FilePath = destinationPath,
                    FileName = originalFileName,
                    FileSize = fileInfo.Length,
                    ContentType = contentType,
                    UploadDate = DateTime.UtcNow,
                    UploadedBy = _authService.CurrentUser?.AdSoyad ?? "Sistem",
                    Description = description ?? string.Empty
                };

                using var context = _dbContextFactory.CreateDbContext();
                context.Attachments.Add(attachment);
                context.SaveChanges();

                return attachment;
            }
            catch (IOException ex)
            {
                throw new Exception($"Dosya kopyalama hatası: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Stream'den dosya yükle (drag &amp; drop için — Müşteri kapsamlı varlıkları Unified Smart DMS'e delege eder).
        /// </summary>
        public Attachment UploadFromStream(AttachmentEntityType entityType, int entityId, Stream stream, string fileName, string? description = null)
        {
            try
            {
                var cleanFileName = Path.GetFileName(fileName);
                var extension = Path.GetExtension(cleanFileName).ToLowerInvariant();

                // Dosya güvenlik ve boyut doğrulaması (Magic Bytes + Max 25MB)
                FileSecurityValidator.ValidateAttachmentStream(stream, extension);

                if (_customerDocumentService is not null && TryResolveCustomerContext(entityType, entityId, out var customerId, out var category))
                {
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    var bytes = buffer.ToArray();

                    var uploadRequest = new CustomerDocumentUploadRequest
                    {
                        CustomerId = customerId,
                        Category = category,
                        Title = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                        SourceModule = "AttachmentBridge",
                        SourceEntityType = entityType.ToString(),
                        SourceEntityId = entityId,
                        CapturedByOverride = _authService.CurrentUser?.AdSoyad ?? "Sistem"
                    };

                    var result = Task.Run(() => _customerDocumentService.UploadBytesAsync(uploadRequest, bytes, cleanFileName))
                        .GetAwaiter()
                        .GetResult();

                    if (!result.IsSuccess || result.Value is null)
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? "Belge Unified DMS'e kaydedilemedi." : result.Error);

                    return MapDocumentToAttachment(result.Value.Document, entityType, entityId);
                }

                var guidFileName = FileSecurityValidator.GenerateSecureFileName(cleanFileName);
                var destinationPath = Path.Combine(_archivePath, guidFileName);

                using (var fileStream = File.Create(destinationPath))
                {
                    stream.CopyTo(fileStream);
                }

                var fileInfo = new FileInfo(destinationPath);
                var contentType = GetContentType(extension);

                var attachment = new Attachment
                {
                    EntityType = entityType,
                    EntityId = entityId,
                    FilePath = destinationPath,
                    FileName = cleanFileName,
                    FileSize = fileInfo.Length,
                    ContentType = contentType,
                    UploadDate = DateTime.UtcNow,
                    UploadedBy = _authService.CurrentUser?.AdSoyad ?? "Sistem",
                    Description = description ?? string.Empty
                };

                using var context = _dbContextFactory.CreateDbContext();
                context.Attachments.Add(attachment);
                context.SaveChanges();

                return attachment;
            }
            catch (Exception ex)
            {
                throw new Exception($"Dosya yükleme hatası: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Entity'ye bağlı ekleri listele
        /// </summary>
        public List<Attachment> GetAttachments(AttachmentEntityType entityType, int entityId)
        {
            using var context = _dbContextFactory.CreateDbContext();
            return context.Attachments
                .Where(a => a.EntityType == entityType && a.EntityId == entityId)
                .OrderByDescending(a => a.UploadDate)
                .ToList();
        }

        /// <summary>
        /// Tek ek getir
        /// </summary>
        public Attachment? GetById(int id)
        {
            using var context = _dbContextFactory.CreateDbContext();
            return context.Attachments.Find(id);
        }

        /// <summary>
        /// Eki sil (dosya + veritabanı)
        /// </summary>
        public bool DeleteAttachment(int id)
        {
            try
            {
                using var context = _dbContextFactory.CreateDbContext();
                var attachment = context.Attachments.Find(id);
                if (attachment == null) return false;

                if (File.Exists(attachment.FilePath))
                {
                    File.Delete(attachment.FilePath);
                }

                context.Attachments.Remove(attachment);
                context.SaveChanges();

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Dosyayı aç (varsayılan uygulama ile)
        /// </summary>
        public void OpenFile(Attachment attachment)
        {
            var resolvedPath = EvidenceStorageHelper.ResolveFullPath(attachment.FilePath);
            if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                throw new FileNotFoundException("Dosya bulunamadı.", attachment.FilePath);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = resolvedPath,
                UseShellExecute = true
            });
        }

        private bool TryResolveCustomerContext(
            AttachmentEntityType entityType,
            int entityId,
            out int customerId,
            out CustomerDocumentCategory category)
        {
            customerId = 0;
            category = CustomerDocumentCategory.Other;

            if (entityId <= 0)
                return false;

            switch (entityType)
            {
                case AttachmentEntityType.Customer:
                    customerId = entityId;
                    category = CustomerDocumentCategory.Other;
                    return true;

                case AttachmentEntityType.ServiceJob:
                {
                    using var context = _dbContextFactory.CreateDbContext();
                    var resolved = context.ServiceJobs
                        .AsNoTracking()
                        .Where(j => j.Id == entityId)
                        .Select(j => (int?)j.CustomerId)
                        .FirstOrDefault();
                    if (!resolved.HasValue || resolved.Value <= 0)
                        return false;
                    customerId = resolved.Value;
                    category = CustomerDocumentCategory.ServiceDelivery;
                    return true;
                }

                case AttachmentEntityType.Quote:
                {
                    using var context = _dbContextFactory.CreateDbContext();
                    var resolved = context.Quotes
                        .AsNoTracking()
                        .Where(q => q.Id == entityId)
                        .Select(q => q.CustomerId)
                        .FirstOrDefault();
                    if (!resolved.HasValue || resolved.Value <= 0)
                        return false;
                    customerId = resolved.Value;
                    category = CustomerDocumentCategory.QuoteContract;
                    return true;
                }

                case AttachmentEntityType.Invoice:
                {
                    using var context = _dbContextFactory.CreateDbContext();
                    var resolved = context.SalesOrders
                        .AsNoTracking()
                        .Where(s => s.Id == entityId)
                        .Select(s => s.CustomerId)
                        .FirstOrDefault();
                    if (!resolved.HasValue || resolved.Value <= 0)
                        return false;
                    customerId = resolved.Value;
                    category = CustomerDocumentCategory.InvoiceReceipt;
                    return true;
                }

                default:
                    return false;
            }
        }

        private Attachment MapDocumentToAttachment(CustomerDocumentDto doc, AttachmentEntityType entityType, int entityId) => new()
        {
            Id = doc.Id <= int.MaxValue ? (int)doc.Id : 0,
            EntityType = entityType,
            EntityId = entityId,
            FileName = doc.OriginalFileName,
            FilePath = _customerDocumentService?.ResolveFullPath(doc.RelativePath) ?? doc.RelativePath,
            Path = doc.RelativePath,
            FileSize = doc.ByteSize,
            ContentType = doc.MimeType,
            UploadDate = doc.CapturedAtUtc,
            UploadedBy = doc.CapturedBy,
            Description = doc.Title
        };

        private static string GetContentType(string extension)
        {
            return extension switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                ".webp" => "image/webp",
                ".pdf" => "application/pdf",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".txt" => "text/plain",
                ".zip" => "application/zip",
                _ => "application/octet-stream"
            };
        }
    }
}
