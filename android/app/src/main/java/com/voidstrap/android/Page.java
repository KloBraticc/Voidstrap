package com.voidstrap.android;

import android.content.Context;
import android.view.View;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AppCompatActivity;
import androidx.fragment.app.Fragment;

public abstract class Page extends Fragment {
    protected Store store;
    private final Runnable listener = this::refreshIfShown;

    protected Page(int layout) {
        super(layout);
    }

    @Override
    public void onAttach(@NonNull Context context) {
        super.onAttach(context);
        store = Store.get(context);
    }

    @Override
    public void onStart() {
        super.onStart();
        store.observe(listener);
        refreshIfShown();
    }

    @Override
    public void onStop() {
        store.unobserve(listener);
        super.onStop();
    }

    @Override
    public void onHiddenChanged(boolean hidden) {
        super.onHiddenChanged(hidden);
        if (!hidden) refreshIfShown();
    }

    private void refreshIfShown() {
        if (getView() != null && !isHidden()) refresh();
    }

    @Nullable
    protected CharSequence title() {
        return null;
    }

    protected boolean back() {
        return false;
    }

    protected void home() {
        while (back()) continue;
        ((MainActivity) host()).pageChanged();
        View v = getView();
        if (v == null) return;
        ScrollPane scroll = ScrollPane.shown(v);
        if (scroll != null) scroll.smoothScrollTo(0, 0);
    }

    protected void open(int section) {
    }

    final void reveal(int section, @Nullable String row) {
        if (section >= 0) open(section);
        ((MainActivity) host()).pageChanged();
        View v = getView();
        if (row != null && v != null) Reveal.row(v, row);
    }

    protected AppCompatActivity host() {
        return (AppCompatActivity) requireActivity();
    }

    protected abstract void refresh();
}
