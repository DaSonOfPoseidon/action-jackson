---
title: Rebuilding actionjacksoninstalls.com
date: 2026-12-03
summary: Why the site moved from one Next.js app to prerendered Angular sites on a Raspberry Pi, with the API on a home PC, and what that changed.
---

PLACEHOLDER: a first line in Jackson's own voice, about why this rebuild was worth a weekend (or several).

## Where it started

The first version of this site was one Next.js app with an Express API and a Mongo database behind it. It served the
home networking business, the developer portfolio and an admin dashboard from the same codebase, split by the domain
name in the request.

It worked, but everything depended on everything else. If the machine with the database was off, the pages were off
too, even the ones that never needed a database.

## What it is now

The site is now a small family of sites, each with its own address:

- the main site, where you are reading this, which points to the others;
- a home networking site, with a consultation form, a quote builder and booking;
- a car audio and remote start site;
- a developer portfolio;
- one admin site for all of them.

Each one is its own Angular app. The public ones are **prerendered**: the pages are built as plain HTML files ahead of
time, so nothing has to run to show them.

## The two halves

The web side runs on a Raspberry Pi. It is a small ASP.NET Core program that picks the site from the address, serves that
site's files, and passes requests for `/api/` on to the API.

The API is a second ASP.NET Core program with a PostgreSQL database behind it, and it runs on a PC at home. It handles
the forms, the bookings and the admin.

The point of the split is the one failure above. With the PC off, every public page still loads, because the Pi serves
it without asking the API anything. The forms notice that the API is not answering and say so, instead of failing without a word.

PLACEHOLDER: what it was like to switch to ASP.NET Core and Angular after Node, and what Jackson would do differently.

## Analytics without cookies

The sites count visits and record page speed and browser errors, but without a cookie, an identifier or an IP address.
A page sends a small report to the API. For a visit the server keeps the page, the host of the site you came from, a
coarse device class, the country and the time; for page speed, the page and the timing; for a browser error, the
kind of error, its message, the page, the error's stack trace (the list of functions that were running when it
failed, cut to a few thousand characters) and the browser's name and version string, with a count of how often the same
error happened. It never keeps who you are. A browser that sends *Do Not
Track* or *Global Privacy Control* sends nothing at all.

## Contrast you can read

The colours the sites' text is drawn in come from one shared palette, and every text and background pair in it is
checked against the strictest level of the web accessibility guidelines (WCAG AAA, a contrast of at least 7:1 for
normal text). The check runs with the tests on every change, so a palette colour that is too faint is caught before
it reaches the sites.

## What is next

PLACEHOLDER: what Jackson wants to write about next, and anything he would like readers to try on the sites.
