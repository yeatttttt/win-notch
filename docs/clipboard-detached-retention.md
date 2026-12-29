# Clipboard detached row lifecycle

## Reproduced on 90ce3f1

The transfer page is cached after leaving Files. Each rendered clipboard row holds its Snippet in action/menu closures and its full decoded BitmapSource as Image.Source (not a separate tiny thumbnail). The existing automatic capture callback re-renders only while CurrentWidget is TransferPage; the previous Unloaded handler cancelled modal/group editing but retained built rows, and had no Loaded refresh. Therefore after leaving the section, the cached visuals keep an old copy of identities/payload even if the bounded history normally evicts those images. Reopening can also display old rows until another render.

Both real detached legacy and Parallel layouts were independently verified with a fake BitmapSource, 50 in-memory synthetic entries, image filter and a pending clear confirmation: Unloaded left the old bitmap in rows. No real clipboard, GC.Collect, working-set trim, or process dump was needed for the object-graph proof.

## Correction

The cached page retains only its selection/group metadata and the actual history model, not its detached row visuals. Unloaded marks the presenter detached, closes row-local menus/placement targets and clears the visual collection, then performs existing cancellation of clear/group edit. Late Render calls in this detached state may update semantic status but cannot rebuild payload rows. Loaded removes the gate and rebuilds the current history using the prior selected filter. Real model, clipboard collector, 50-item and 64 MiB image budget, group metadata, favorites, clear eligibility and capture revision are unchanged.

Fixtures use only two frozen 128×128 synthetic bitmaps, actual page event handlers, normal Remember eviction and logical tree inspection. They cover both layouts, pending clear cancellation, release of visual row and bitmap references, new capture while detached, late Render, fresh snapshot after reattach, prior image filter and custom group selection, retained favorite/explicit group, repeated detach. No user clipboard or notes, no live app.

An old visible image set could represent up to the existing 64 MiB decoded payload budget; detached cached row retention may therefore keep that stale payload in addition to the current budget after eviction. This is a bounded unwanted strong-reference path, not proof of any particular resident memory saving or unbounded leak. Test asserts absence of live row references, not forced collection or actual RSS reduction. CLR/WPF/native resource reclamation timing and the live user's RAM require separate observation.