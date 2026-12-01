// Acceso de solo lectura a bases SQLite con winsqlite3.dll (incluida en Windows 10 y 11).
using System;
using System.Runtime.InteropServices;
using System.Text;

// Las DLL nativas se cargan solo desde System32 (nunca desde la carpeta del programa).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Tokenmeter
{
    delegate void RowCallback(long idx, int len);

    sealed class SqliteDb : IDisposable
    {
        const string DLL = "winsqlite3.dll";
        const int MAX_BLOB = 16 << 20;   // filas mayores se ignoran
        const int SQLITE_OK = 0, SQLITE_ROW = 100, SQLITE_OPEN_READONLY = 1;

        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_step(IntPtr stmt);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern long sqlite3_column_int64(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_finalize(IntPtr stmt);

        IntPtr db;

        public static SqliteDb OpenReadOnly(string path)
        {
            IntPtr h;
            byte[] name = Encoding.UTF8.GetBytes(path + "\0");
            int rc = sqlite3_open_v2(name, out h, SQLITE_OPEN_READONLY, IntPtr.Zero);
            if (rc != SQLITE_OK) { if (h != IntPtr.Zero) sqlite3_close_v2(h); return null; }
            sqlite3_busy_timeout(h, 2000);
            return new SqliteDb { db = h };
        }

        // Ejecuta la consulta y llama a cb por fila. Columnas: (idx INTEGER, blob) o, con blobOnly, (blob).
        // El blob se copia a buffer, que crece si hace falta.
        public bool Query(string sql, long arg, ref byte[] buffer, RowCallback cb, bool blobOnly = false)
        {
            IntPtr st;
            byte[] q = Encoding.UTF8.GetBytes(sql + "\0");
            if (sqlite3_prepare_v2(db, q, -1, out st, IntPtr.Zero) != SQLITE_OK || st == IntPtr.Zero) return false;
            try
            {
                if (sql.Contains("?1")) sqlite3_bind_int64(st, 1, arg);
                int bc = blobOnly ? 0 : 1;
                int rc;
                while ((rc = sqlite3_step(st)) == SQLITE_ROW)
                {
                    long idx = blobOnly ? 0 : sqlite3_column_int64(st, 0);
                    IntPtr p = sqlite3_column_blob(st, bc);
                    int len = sqlite3_column_bytes(st, bc);
                    if (p == IntPtr.Zero || len <= 0 || len > MAX_BLOB) { cb(idx, 0); continue; }
                    if (buffer.Length < len)
                    {
                        int size = buffer.Length;
                        while (size < len) size *= 2;
                        buffer = new byte[size];
                    }
                    Marshal.Copy(p, buffer, 0, len);
                    cb(idx, len);
                }
                return rc == 101;   // SQLITE_DONE
            }
            finally { sqlite3_finalize(st); }
        }

        public void Dispose()
        {
            if (db != IntPtr.Zero) { sqlite3_close_v2(db); db = IntPtr.Zero; }
        }
    }
}
