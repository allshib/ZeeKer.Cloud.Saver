using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ZeeKer.Cloud.Saver.Core.Models;
public sealed class WebDavMeta
{
    public bool Exists { get; init; }
    public string? ETag { get; set; }                    // например: "5f1a..."
    public long? ContentLength { get; init; }             // байты
    public DateTimeOffset? LastModified { get; init; }    // из Last-Modified
    public string? OcChecksum { get; init; }              // Nextcloud/OwnCloud: oc:checksum (если доступно)
}