package com.voidstrap.android;

import android.animation.ObjectAnimator;
import android.graphics.Rect;
import android.graphics.drawable.GradientDrawable;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewParent;

import androidx.core.widget.NestedScrollView;

final class Reveal {
    private static final int TRIES = 20;
    private static final long WAIT_MS = 100;
    private static final long FLASH_MS = 1800;

    private Reveal() {
    }

    static void mark(View row, CharSequence title) {
        row.setTag(R.id.vs_row_key, title == null ? null : title.toString());
    }

    static void row(View root, String title) {
        find(root, title, TRIES);
    }

    private static void find(View root, String title, int tries) {
        root.postDelayed(() -> {
            if (!root.isAttachedToWindow()) return;
            View row = search(root, title);
            if (row == null || row.getHeight() == 0) {
                if (tries > 0) find(root, title, tries - 1);
                return;
            }
            Crash.run("reveal row", () -> show(row));
        }, WAIT_MS);
    }

    private static View search(View v, String title) {
        if (v.getVisibility() != View.VISIBLE) return null;
        if (title.equals(v.getTag(R.id.vs_row_key))) return v;
        if (!(v instanceof ViewGroup)) return null;
        ViewGroup g = (ViewGroup) v;
        for (int i = 0; i < g.getChildCount(); i++) {
            View found = search(g.getChildAt(i), title);
            if (found != null) return found;
        }
        return null;
    }

    private static void show(View row) {
        for (ViewParent p = row.getParent(); p instanceof View; p = p.getParent()) {
            if (!(p instanceof NestedScrollView)) continue;
            NestedScrollView scroll = (NestedScrollView) p;
            Rect at = new Rect();
            row.getDrawingRect(at);
            scroll.offsetDescendantRectToMyCoords(row, at);
            scroll.smoothScrollTo(0, Math.max(0, at.centerY() - scroll.getHeight() / 2));
            break;
        }
        GradientDrawable glow = new GradientDrawable();
        glow.setColor(Ui.attr(row.getContext(), androidx.appcompat.R.attr.colorPrimary));
        glow.setCornerRadius(row.getResources().getDimension(R.dimen.vs_radius_control));
        glow.setBounds(0, 0, row.getWidth(), row.getHeight());
        glow.setAlpha(0);
        row.getOverlay().add(glow);
        ObjectAnimator flash = ObjectAnimator.ofInt(glow, "alpha", 0, 90, 60, 90, 0);
        flash.setDuration(FLASH_MS);
        flash.setStartDelay(200);
        flash.addListener(new android.animation.AnimatorListenerAdapter() {
            @Override
            public void onAnimationEnd(android.animation.Animator animation) {
                row.getOverlay().remove(glow);
            }
        });
        flash.start();
        row.requestFocus();
    }
}
