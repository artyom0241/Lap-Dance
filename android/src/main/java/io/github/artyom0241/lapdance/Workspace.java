package io.github.artyom0241.lapdance;

import java.util.ArrayList;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class Workspace {
    static final int DATA=1, RANGE=2, CURSOR=4, PREVIEW=8, MODE=16;
    static final int DIAGRAM=0, PHOTO=1, HIDDEN=2;
    interface Listener { void changed(int flags); }
    final List<Listener> listeners = new ArrayList<>();
    Comparison data;
    Pair point;
    int mode = DIAGRAM;
    double start, end, cursor, previewStart, previewEnd;
    boolean pinned, selecting;
    private boolean pendingFocus;

    void changed(int flags) { for (Listener listener : listeners) listener.changed(flags); }

    void load(Comparison comparison) {
        data = comparison;
        start = 0; end = data == null ? 0 : data.length;
        pinned = false; selecting = false;
        cursor = data == null ? 0 : data.peakOffset;
        point = data == null ? null : data.at(cursor);
        pendingFocus = true;
        changed(DATA | RANGE | CURSOR | MODE);
    }

    void mode(int choice) {
        if (mode == choice) return;
        mode = choice;
        pendingFocus = true;
        changed(MODE);
    }

    int activeMode() {
        return mode == PHOTO && (data == null || data.maps.photo == null) ? DIAGRAM : mode;
    }

    boolean focusMap() { return pendingFocus; }

    void point(double station, boolean lock) {
        if (data == null || !Double.isFinite(station)) return;
        cursor = clamp(station, 0, data.length);
        pinned = lock;
        point = data.at(cursor);
        changed(CURSOR);
    }

    void togglePin() {
        if (data == null) return;
        pinned = !pinned;
        changed(CURSOR);
    }

    void preview(double a, double b) {
        if (data == null) return;
        previewStart = clamp(Math.min(a,b),0,data.length);
        previewEnd = clamp(Math.max(a,b),0,data.length);
        selecting = previewEnd - previewStart > .1;
        changed(PREVIEW);
    }

    void cancelPreview() {
        if (!selecting) return;
        selecting = false;
        changed(PREVIEW);
    }

    void window(double a, double b, boolean focus) {
        if (data == null) return;
        selecting = false;
        double width = clamp(Math.abs(b-a), Math.min(30,data.length),data.length);
        start = clamp(Math.min(a,b), 0,data.length-width);
        end = start+width;
        if (cursor < start || cursor > end) {
            pinned = false;
            cursor = (start+end)*.5;
            point = data.at(cursor);
        }
        pendingFocus = focus;
        changed(RANGE | CURSOR | PREVIEW);
    }

    boolean section() { return data != null && end-start < data.length-.1; }
}
