package com.voidstrap.android;

import android.content.res.TypedArray;
import android.util.AttributeSet;
import android.view.View;

final class Width {
    private final View view;
    private final int max;
    private final int start;
    private final int end;

    Width(View view, AttributeSet attrs) {
        this.view = view;
        TypedArray a = view.getContext().obtainStyledAttributes(attrs, new int[]{android.R.attr.maxWidth});
        max = a.getDimensionPixelSize(0, 0);
        a.recycle();
        start = view.getPaddingStart();
        end = view.getPaddingEnd();
    }

    void fit(int widthMeasureSpec) {
        if (max == 0) return;
        int side = Math.max(0, (View.MeasureSpec.getSize(widthMeasureSpec) - max) / 2);
        if (view.getPaddingStart() == start + side && view.getPaddingEnd() == end + side) return;
        view.setPaddingRelative(start + side, view.getPaddingTop(), end + side, view.getPaddingBottom());
    }
}
