package com.voidstrap.android;

import android.content.Context;
import android.util.AttributeSet;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;

import androidx.core.widget.NestedScrollView;

public class ScrollPane extends NestedScrollView {
    private final Scrollbar bar;
    private final Width width;

    public ScrollPane(Context context) {
        this(context, null);
    }

    public ScrollPane(Context context, AttributeSet attrs) {
        this(context, attrs, androidx.core.R.attr.nestedScrollViewStyle);
    }

    public ScrollPane(Context context, AttributeSet attrs, int defStyleAttr) {
        super(context, attrs, defStyleAttr);
        bar = Scrollbar.attach(this, offset -> scrollTo(getScrollX(), offset));
        width = new Width(this, attrs);
    }

    static ScrollPane shown(View v) {
        if (v.getVisibility() != VISIBLE) return null;
        if (v instanceof ScrollPane) return (ScrollPane) v;
        if (!(v instanceof ViewGroup)) return null;
        ViewGroup g = (ViewGroup) v;
        for (int i = 0; i < g.getChildCount(); i++) {
            ScrollPane found = shown(g.getChildAt(i));
            if (found != null) return found;
        }
        return null;
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        width.fit(widthMeasureSpec);
        super.onMeasure(widthMeasureSpec, heightMeasureSpec);
    }

    @Override
    protected void onScrollChanged(int l, int t, int oldl, int oldt) {
        super.onScrollChanged(l, t, oldl, oldt);
        if (bar != null) bar.onScrolled();
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        return bar.handle(ev) || super.dispatchTouchEvent(ev);
    }
}
