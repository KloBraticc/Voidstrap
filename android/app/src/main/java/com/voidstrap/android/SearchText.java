package com.voidstrap.android;

import java.text.Normalizer;
import java.util.Locale;

final class SearchText {
    private static final String SPECIAL = "ßøłıđðþæœ";
    private static final String[] PLAIN = {"ss", "o", "l", "i", "d", "d", "th", "ae", "oe"};

    final String source;
    final String letters;
    final String[] words;

    SearchText(String source) {
        this.source = source;
        letters = fold(source);
        words = letters.isEmpty() ? new String[0] : letters.split(" ");
    }

    static String fold(String text) {
        String plain = Normalizer.normalize(text == null ? "" : text, Normalizer.Form.NFKD).toLowerCase(Locale.ROOT);
        StringBuilder out = new StringBuilder(plain.length());
        boolean gap = false;
        for (int i = 0; i < plain.length(); ) {
            int letter = plain.codePointAt(i);
            i += Character.charCount(letter);
            if (Character.getType(letter) == Character.NON_SPACING_MARK) continue;
            if (!Character.isLetterOrDigit(letter) && Character.getType(letter) != Character.COMBINING_SPACING_MARK) {
                gap = out.length() > 0;
                continue;
            }
            if (gap) out.append(' ');
            gap = false;
            int special = SPECIAL.indexOf(letter);
            if (special >= 0) out.append(PLAIN[special]);
            else out.appendCodePoint(letter);
        }
        return Normalizer.normalize(out, Normalizer.Form.NFC);
    }

    boolean isIn(String... texts) {
        for (String word : words) {
            boolean found = false;
            for (String text : texts) found |= text != null && fold(text).contains(word);
            if (!found) return false;
        }
        return true;
    }

    double likeness(String wanted, boolean typos) {
        int at = letters.indexOf(wanted);
        if (at >= 0) {
            for (; at >= 0; at = letters.indexOf(wanted, at + 1)) {
                if (at > 0 && letters.charAt(at - 1) != ' ') continue;
                int end = at + wanted.length();
                boolean whole = end == letters.length() || letters.charAt(end) == ' ';
                return whole ? 1 : 0.9;
            }
            return wanted.length() > 2 || wanted.codePointAt(0) > 0x2E80 ? 0.6 : 0;
        }
        return typos && closest(wanted) != null ? 0.5 : 0;
    }

    String closest(String wanted) {
        int allowed = wanted.length() < 4 ? 0 : wanted.length() < 8 ? 1 : 2;
        if (allowed == 0) return null;
        String best = null;
        for (String word : words) {
            int away = Math.min(distance(wanted, word, allowed), distance(wanted, word.substring(0, Math.min(word.length(), wanted.length())), allowed));
            if (away > allowed) continue;
            allowed = away;
            best = word;
        }
        return best;
    }

    private static int distance(String a, String b, int allowed) {
        if (Math.abs(a.length() - b.length()) > allowed) return allowed + 1;
        int[][] rows = new int[a.length() + 1][b.length() + 1];
        for (int i = 0; i <= a.length(); i++) rows[i][0] = i;
        for (int j = 0; j <= b.length(); j++) rows[0][j] = j;
        for (int i = 1; i <= a.length(); i++) {
            for (int j = 1; j <= b.length(); j++) {
                int cost = a.charAt(i - 1) == b.charAt(j - 1) ? 0 : 1;
                rows[i][j] = Math.min(Math.min(rows[i - 1][j], rows[i][j - 1]) + 1, rows[i - 1][j - 1] + cost);
                if (i > 1 && j > 1 && a.charAt(i - 1) == b.charAt(j - 2) && a.charAt(i - 2) == b.charAt(j - 1)) rows[i][j] = Math.min(rows[i][j], rows[i - 2][j - 2] + 1);
            }
        }
        return rows[a.length()][b.length()];
    }
}
