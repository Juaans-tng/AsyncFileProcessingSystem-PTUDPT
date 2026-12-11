using System.Text.Json.Serialization;

namespace FileProcessing.Contracts.Enums;

/// <summary>
/// Loại thao tác xử lý tệp bất đồng bộ.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileOperationType
{
    /// <summary>
    /// Nén tệp gốc thành định dạng .zip.
    /// </summary>
    CompressZip = 0,

    /// <summary>
    /// Tạo ảnh thu nhỏ 200x200 (nếu là tệp ảnh) hoặc tạo bản tóm tắt/chuyển đổi chữ hoa (nếu là tệp văn bản .txt/.md).
    /// </summary>
    CreateThumbnail = 1
}
