package com.voidstrap.android;

import android.content.Context;
import android.util.AttributeSet;
import android.widget.LinearLayout;

public final class Column extends LinearLayout {
    private final Width width;

    public Column(Context context, AttributeSet attrs) {
        super(context, attrs);
        width = new Width(this, attrs);
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        width.fit(widthMeasureSpec);
        super.onMeasure(widthMeasureSpec, heightMeasureSpec);
    }
}
