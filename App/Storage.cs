using Android.Content;
using Android.Database.Sqlite;
using Android.Provider;
using Android.Webkit;
using Checkin;
using Uri = Android.Net.Uri;

namespace EventApp;

sealed class Storage(Context context) : SQLiteOpenHelper(context, "checkins.db", null, 1)
{
    public static event Action? Changed;
    public override void OnCreate(SQLiteDatabase? db) => db!.ExecSQL("CREATE TABLE entries(id INTEGER PRIMARY KEY, stamp TEXT NOT NULL, value BLOB NOT NULL)");
    public override void OnUpgrade(SQLiteDatabase? db, int oldVersion, int newVersion) => throw new NotSupportedException();
    public void Add(string data)
    {
        using var row = new ContentValues();
        row.Put("stamp", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture));
        row.Put("value", System.Text.Encoding.UTF8.GetBytes(data));
        WritableDatabase!.InsertOrThrow("entries", null, row);
        Changed?.Invoke();
    }
    public Entry[] Read()
    {
        using var c = ReadableDatabase!.RawQuery("SELECT stamp,value FROM entries ORDER BY id", null);
        var result = new List<Entry>();
        while (c!.MoveToNext()) result.Add(new(c.GetString(0)!, System.Text.Encoding.UTF8.GetString(c.GetBlob(1)!)));
        return result.ToArray();
    }
    public void ClearAll() { WritableDatabase!.Delete("entries", null, null); Changed?.Invoke(); }
}

static class Filesite
{
    public static Checkin.Resource? Open(Context context, string[] parts)
    {
        var prefs = context.GetSharedPreferences("settings", FileCreationMode.Private)!;
        var tree = Uri.Parse(prefs.GetString("tree", null) ?? throw new InvalidOperationException());
        var id = DocumentsContract.GetTreeDocumentId(tree);
        var resolver = context.ContentResolver!;
        foreach (string part in parts)
        {
            var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, id);
            using var c = resolver.Query(children!, ["document_id", "_display_name"], null, null, null);
            id = null;
            while (c!.MoveToNext())
                if (c.GetString(1) == part) { id = c.GetString(0); break; }
            if (id == null) return null;
        }
        var doc = DocumentsContract.BuildDocumentUriUsingTree(tree, id);
        string ext = Path.GetExtension(parts[^1]).TrimStart('.').ToLowerInvariant();
        string mime = ext switch
        {
            "html" or "htm" => "text/html; charset=utf-8",
            "css" => "text/css; charset=utf-8",
            "js" or "mjs" => "text/javascript; charset=utf-8",
            "svg" => "image/svg+xml",
            "json" => "application/json",
            "wasm" => "application/wasm",
            _ => MimeTypeMap.Singleton!.GetMimeTypeFromExtension(ext) ?? "application/octet-stream"
        };
        return new(resolver.OpenInputStream(doc!)!, mime);
    }
}
