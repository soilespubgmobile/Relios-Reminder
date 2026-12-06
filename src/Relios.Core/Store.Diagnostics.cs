using Microsoft.Data.Sqlite;
using System.Globalization;
using SQLitePCL;

namespace Relios.Core;

public sealed partial class Store
{
    public string CheckIntegrity(CancellationToken cancellationToken=default)=>
        InspectSnapshot(cancellationToken,(connection,transaction)=>InspectIntegrity(connection,transaction));

    public string DiagnosticReport(CancellationToken cancellationToken=default)=>
        InspectSnapshot(cancellationToken,(connection,transaction)=>string.Join(Environment.NewLine,new[]
        {
            "Relios Reminder — yerel tanılama",
            "Sürüm: "+(typeof(Store).Assembly.GetName().Version?.ToString()??"bilinmiyor"),
            "UTC: "+Utc(DateTimeOffset.UtcNow),
            "Veri biçimi: "+Convert.ToString(InspectScalar(connection,transaction,"PRAGMA user_version;"),CultureInfo.InvariantCulture),
            "Bütünlük: "+InspectIntegrity(connection,transaction),
            "Hatırlatma sayısı: "+Convert.ToString(InspectScalar(connection,transaction,"SELECT COUNT(*) FROM reminders;"),CultureInfo.InvariantCulture),
            "Bekleyen alarm sayısı: "+Convert.ToString(InspectScalar(connection,transaction,"SELECT COUNT(*) FROM pending;"),CultureInfo.InvariantCulture),
            "Not sayısı: "+Convert.ToString(InspectScalar(connection,transaction,"SELECT COUNT(*) FROM notes;"),CultureInfo.InvariantCulture),
            "Başlıklar, not içerikleri, dosya yolları ve kullanıcı adı rapora eklenmez.",
            "Bu rapor otomatik olarak hiçbir yere gönderilmez."
        }));

    private T InspectSnapshot<T>(CancellationToken caller,Func<SqliteConnection,SqliteTransaction,T> inspect)
    {
        T? result=default;
        // Serialize maintenance and own its connection until complete, but never hold the
        // main Store gate while checking a potentially large database.
        WithBackupLock(caller,token=>
        {
            using var connection=ReadOnlyConnection(file);connection.Open();
            using var interrupt=token.Register(()=>raw.sqlite3_interrupt(connection.Handle!));
            raw.sqlite3_progress_handler(connection.Handle!,1000,_=>token.IsCancellationRequested ? 1 : 0,null);
            try
            {
                token.ThrowIfCancellationRequested();
                using var read=connection.BeginTransaction(deferred:true);
                InspectScalar(connection,read,"SELECT COUNT(*) FROM sqlite_master;");
                result=inspect(connection,read);
                token.ThrowIfCancellationRequested();
            }
            catch(SqliteException) when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
            finally{raw.sqlite3_progress_handler(connection.Handle!,0,null,null);}
        });
        return result!;
    }

    private static string InspectIntegrity(SqliteConnection connection,SqliteTransaction transaction)
    {
        string integrity=InspectScalar(connection,transaction,"PRAGMA quick_check;")?.ToString()??"Bilinmiyor";
        if(integrity!="ok")return integrity;
        using var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="PRAGMA foreign_key_check;";
        using var reader=command.ExecuteReader();return reader.Read() ? "Kayıt ilişkileri doğrulanamadı." : "ok";
    }

    private static object? InspectScalar(SqliteConnection connection,SqliteTransaction transaction,string sql)
    {
        using var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText=sql;return command.ExecuteScalar();
    }
}
