// 各 Dispatch 文件共用同一组命名空间，集中到全局 using，避免每个文件重复 16 行。
global using System.Collections.Concurrent;
global using System.Text.RegularExpressions;
global using System.Diagnostics;
global using System.IO.Compression;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using Starcloud.Core;
global using Starcloud.Core.Models;
global using Starcloud.Core.Plugins;
global using Starcloud.Stellaria.Kernel;
global using Starcloud.Core.Services;
global using Starcloud.Core.Services.Lab;
global using Starcloud.Core.Services.Multiplayer;
global using Starcloud.Core.Services.Projection;
