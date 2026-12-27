package io.github.ralphchr.sukod;

import android.os.Binder;
import android.os.Parcel;
import android.os.ParcelFileDescriptor;
import android.os.RemoteException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;

/**
 * Shizuku starts this in a process with the rights of adb. It can do one thing: list folders with a fixed program.
 * It takes folder paths and never commands, and it can't write, delete or read the content of files.
 */
public final class ListerService extends Binder {
    /** Sends its mount table, then answers each folder path. ShellSession.cs describes the format. */
    public static final String PROGRAM =
            "cat /proc/self/mountinfo; print -n '\\0'\n"
            + "while IFS= read -r -d '' p; do\n"
            // standard error goes into a variable while the entries go straight to the app
            + "{ e=$( { cd \"$p\" && exec find . -mindepth 1 -maxdepth 1 -exec stat -c '%n/%f %s %b %Y %d %i' {} +; }"
            + " 2>&1 >&3 3>&- </dev/null ); s=$?; } 3>&1\n"
            + "print -rn -- \"/$s $e\"; print -n '\\0'\n"
            + "done\n";

    /** Takes a pipe with folder paths and a pipe for the answers. */
    public static final int LIST = 1;

    /** The number that Shizuku uses to end a service. */
    private static final int DESTROY = 16777115;

    @Override
    protected boolean onTransact(int code, Parcel data, Parcel reply, int flags) throws RemoteException {
        if (code == DESTROY)
            System.exit(0);
        if (code != LIST)
            return super.onTransact(code, data, reply, flags);
        InputStream paths = new ParcelFileDescriptor.AutoCloseInputStream(data.readFileDescriptor());
        OutputStream answers = new ParcelFileDescriptor.AutoCloseOutputStream(data.readFileDescriptor());
        try {
            Process shell = new ProcessBuilder("/system/bin/sh", "-c", PROGRAM).start();
            copy(paths, shell.getOutputStream(), shell);
            copy(shell.getInputStream(), answers, shell);
            reply.writeNoException();
        } catch (IOException e) {
            reply.writeException(new IllegalStateException(e.getMessage()));
        }
        return true;
    }

    private static void copy(InputStream from, OutputStream to, Process shell) {
        new Thread(() -> {
            try (InputStream source = from; OutputStream target = to) {
                byte[] buffer = new byte[1 << 16];
                int count;
                while ((count = source.read(buffer)) >= 0) {
                    target.write(buffer, 0, count);
                    target.flush();
                }
            } catch (IOException e) {
                // the app stopped listening
                shell.destroy();
            }
        }).start();
    }
}
