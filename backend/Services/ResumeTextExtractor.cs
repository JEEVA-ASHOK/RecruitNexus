using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;

namespace backend.Services
{
    public sealed class InvalidResumeDocumentException : Exception
    {
        public InvalidResumeDocumentException(string message) : base(message) { }
        public InvalidResumeDocumentException(string message, Exception innerException) : base(message, innerException) { }
    }

    public interface IResumeTextExtractor
    {
        Task<string> ExtractTextAsync(
            Stream content,
            string fileNameOrExtension,
            CancellationToken cancellationToken = default);

        Task<string> TryExtractFromStorageAsync(
            string? storageToken,
            CancellationToken cancellationToken = default);
    }

    public sealed class ResumeTextExtractor : IResumeTextExtractor
    {
        public const int MaxResumeBytes = 5 * 1024 * 1024;
        private const int MaxUncompressedDocxXmlBytes = 10 * 1024 * 1024;
        private const int MaxPdfPages = 100;
        private const int MaxExtractedCharacters = 500_000;

        private readonly IFileStorageService _storage;
        private readonly ILogger<ResumeTextExtractor> _logger;

        public ResumeTextExtractor(IFileStorageService storage, ILogger<ResumeTextExtractor> logger)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<string> ExtractTextAsync(
            Stream content,
            string fileNameOrExtension,
            CancellationToken cancellationToken = default)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));

            string extension = NormalizeExtension(fileNameOrExtension);
            byte[] fileBytes = await ReadBoundedBytesAsync(content, MaxResumeBytes, cancellationToken);

            return extension switch
            {
                ".pdf" => ExtractPdfText(fileBytes, cancellationToken),
                ".docx" => ExtractDocxText(fileBytes, cancellationToken),
                ".txt" => ExtractTxtText(fileBytes),
                _ => throw new InvalidResumeDocumentException("Only PDF, DOCX, and TXT resume files are supported.")
            };
        }

        public async Task<string> TryExtractFromStorageAsync(
            string? storageToken,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storageToken))
            {
                return string.Empty;
            }

            try
            {
                string cleanToken = StorageTokenHelper.ValidateToken(StorageCategory.Resume, storageToken);
                await using var download = await _storage.OpenReadAsync(StorageCategory.Resume, cleanToken, cancellationToken);
                if (download == null)
                {
                    return string.Empty;
                }

                return await ExtractTextAsync(download.Content, cleanToken, cancellationToken);
            }
            catch (InvalidStorageTokenException)
            {
                _logger.LogWarning("Skipped resume extraction due to invalid storage token.");
                return string.Empty;
            }
            catch (InvalidResumeDocumentException ex)
            {
                _logger.LogWarning("Skipped resume extraction due to invalid document structure ({Reason}).", ex.Message);
                return string.Empty;
            }
            catch (StorageNotConfiguredException)
            {
                return string.Empty;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Resume extraction failed unexpectedly ({ErrorType}).", ex.GetType().Name);
                return string.Empty;
            }
        }

        private static string NormalizeExtension(string fileNameOrExtension)
        {
            if (string.IsNullOrWhiteSpace(fileNameOrExtension))
            {
                throw new InvalidResumeDocumentException("Resume file extension is required.");
            }

            string trimmed = fileNameOrExtension.Trim();
            string ext = trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : Path.GetExtension(trimmed).ToLowerInvariant();
            if (ext is not (".pdf" or ".docx" or ".txt"))
            {
                throw new InvalidResumeDocumentException("Only PDF, DOCX, and TXT resume files are supported.");
            }
            return ext;
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
        {
            if (stream.CanSeek && stream.Length > maxBytes)
            {
                throw new InvalidResumeDocumentException("Resume file size must be 5 MB or less.");
            }

            using var ms = new MemoryStream();
            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxBytes)
                {
                    throw new InvalidResumeDocumentException("Resume file size must be 5 MB or less.");
                }
                ms.Write(buffer, 0, bytesRead);
            }

            if (ms.Length == 0)
            {
                throw new InvalidResumeDocumentException("Resume file is empty.");
            }

            return ms.ToArray();
        }

        private static string ExtractPdfText(byte[] fileBytes, CancellationToken cancellationToken)
        {
            try
            {
                using var pdfStream = new MemoryStream(fileBytes, writable: false);
                using var document = PdfDocument.Open(pdfStream);
                var sb = new StringBuilder();
                int pageCount = 0;

                foreach (var page in document.GetPages())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pageCount++;
                    if (pageCount > MaxPdfPages)
                    {
                        break;
                    }

                    string pageText = page.Text ?? string.Empty;
                    int remaining = MaxExtractedCharacters - sb.Length;
                    if (remaining <= 0)
                    {
                        break;
                    }

                    if (pageText.Length > remaining)
                    {
                        sb.Append(pageText.AsSpan(0, remaining));
                        break;
                    }

                    sb.AppendLine(pageText);
                }

                return sb.ToString();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidResumeDocumentException(
                    "Failed to parse PDF resume file. Please ensure the document is valid and unencrypted.",
                    ex);
            }
        }

        private static string ExtractDocxText(byte[] fileBytes, CancellationToken cancellationToken)
        {
            try
            {
                using var zipStream = new MemoryStream(fileBytes, writable: false);
                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);
                var entry = archive.GetEntry("word/document.xml");
                if (entry == null)
                {
                    throw new InvalidResumeDocumentException("Invalid DOCX structure: missing word/document.xml.");
                }

                using var entryStream = entry.Open();
                byte[] xmlBytes = ReadBoundedEntrySync(entryStream, MaxUncompressedDocxXmlBytes, cancellationToken);

                using var boundedXmlStream = new MemoryStream(xmlBytes, writable: false);
                var xmlSettings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 5_000_000,
                    MaxCharactersFromEntities = 1024
                };

                using var xmlReader = XmlReader.Create(boundedXmlStream, xmlSettings);
                var doc = XDocument.Load(xmlReader);
                var sb = new StringBuilder();
                foreach (var textNode in doc.Descendants().Where(e => e.Name.LocalName == "t"))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string val = textNode.Value;
                    if (string.IsNullOrEmpty(val)) continue;
                    if (sb.Length > 0) sb.Append(' ');
                    if (sb.Length + val.Length > MaxExtractedCharacters)
                    {
                        int take = MaxExtractedCharacters - sb.Length;
                        if (take > 0) sb.Append(val.AsSpan(0, take));
                        break;
                    }
                    sb.Append(val);
                }

                return sb.ToString();
            }
            catch (InvalidResumeDocumentException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidResumeDocumentException(
                    "Failed to parse DOCX resume file. Please ensure the document is valid and unencrypted.",
                    ex);
            }
        }

        private static byte[] ReadBoundedEntrySync(Stream entryStream, int maxBytes, CancellationToken cancellationToken)
        {
            using var ms = new MemoryStream();
            byte[] buffer = new byte[16384];
            int total = 0;
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidResumeDocumentException("DOCX document.xml exceeds maximum allowed uncompressed size.");
                }
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        private static string ExtractTxtText(byte[] fileBytes)
        {
            foreach (byte b in fileBytes)
            {
                if (b == 0x00 || (b < 0x20 && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n'))
                {
                    throw new InvalidResumeDocumentException("Invalid TXT resume content. Binary control characters are not allowed.");
                }
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                string text = strictUtf8.GetString(fileBytes);
                return text.Length > MaxExtractedCharacters ? text[..MaxExtractedCharacters] : text;
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidResumeDocumentException("Invalid TXT resume encoding. File must be valid UTF-8 text.", ex);
            }
        }
    }
}
