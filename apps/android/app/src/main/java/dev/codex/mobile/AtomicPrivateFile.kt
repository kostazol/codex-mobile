package dev.codex.mobile

import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import java.io.File
import java.io.FileInputStream
import java.io.FileNotFoundException
import java.io.IOException

/** Callers serialize access to each file, including legacy backup recovery. */
internal class AtomicPrivateFile(private val base: File) {
    private val backup = File(base.path + ".bak")
    private val staged = File(base.path + ".new")

    fun openRead(): FileInputStream? {
        recoverBackup()
        return try {
            FileInputStream(base)
        } catch (error: FileNotFoundException) {
            if (base.exists()) throw error
            null
        }
    }

    fun write(bytes: ByteArray) {
        recoverBackup()
        try {
            staged.outputStream().use { output ->
                output.write(bytes)
                output.fd.sync()
            }
            replace(staged)
        } finally {
            // After a successful rename there is no staged file to remove.
            if (staged.isFile) staged.delete()
        }
    }

    private fun recoverBackup() {
        if (backup.exists()) replace(backup)
    }

    private fun replace(source: File) {
        try {
            val parent = checkNotNull(base.parentFile)
            val directory = Os.open(parent.path, OsConstants.O_RDONLY, 0)
            try {
                Os.rename(source.path, base.path)
                Os.fsync(directory)
            } finally {
                Os.close(directory)
            }
        } catch (error: ErrnoException) {
            throw IOException("Could not commit the private file.", error)
        }
    }
}
